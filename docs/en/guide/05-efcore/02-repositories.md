# Repositories and paging

## Implementing a repository

A repository implementation derives from `RepositoryBase<TContext, TAggregate>` and implements the interface defined in the domain layer.
If the ID type is not `UuidV7`, use `RepositoryBase<TContext, TAggregate, TId>`.

```csharp
using D3Fragments;
using D3Fragments.EFCore;
using Microsoft.EntityFrameworkCore;

public sealed class BookRepository(LibraryDbContext dbContext)
    : RepositoryBase<LibraryDbContext, Book>(dbContext), IBookRepository
{
    protected override IQueryable<Book> AggregateQuery => Set.Include(b => b.Reservations.OrderBy(r => r.Id));

    public Task<List<Book>> FindExpiredHoldsAsync(DateOnly today, CancellationToken cancellationToken = default) =>
        AggregateQuery
            .Where(b => b.Status == BookStatus.OnHold && b.Reservations.Any(r => r.HoldUntil < today))
            .ToListAsync(cancellationToken);
}
```

The base class implements the basic `IRepository` operations (`FindAsync`, `Add`, `Delete`, `CountAsync`, `ExistsAsync`).
Derived classes can use the `DbContext` property and the `Set` property (the `DbSet` of the aggregate root).

Each method only changes the tracking state of the `DbContext`; it does not save anything.
The Unit of Work does the saving.
The only exceptions are `ExecuteImmediateAsync` and `AddRangeImmediateAsync`, described later, which save pending changes but do not commit them (repositories do not commit changes).

### Defining how the aggregate is loaded

The `AggregateQuery` property is the query that loads the whole aggregate, including its child entities.
Its default is `Set`, which loads only the aggregate root.
If the aggregate has child entities, override `AggregateQuery` and load them with `Include` ([DFR0015](../../analyzers/DFR0015.md)).

`FindAsync` and `FindOrThrowAsync` get the aggregate with `AggregateQuery`.
Use `AggregateQuery` in custom query methods as well. Then, when you add a child entity to the aggregate, you only need to change `AggregateQuery`.

`FindAsync` queries the database every time, even if the aggregate is already tracked.
Therefore, an aggregate that has been added with `Add` but not yet saved is not found.
Note that the values of tracked entities are not overwritten by the query results.

### Finding and locking an aggregate

To run operations that use the same aggregate one at a time, use `FindForUpdateAsync` in a query method of the repository.
It finds one aggregate that satisfies a condition, and locks the row of the aggregate root until the transaction ends.

```csharp
// Repository
public Task<Member?> FindForUpdateAsync(UuidV7 id, CancellationToken cancellationToken) =>
    FindForUpdateAsync(m => m.Id == id, cancellationToken);

// Handler (the command implements ITransactionalCommand)
var member = await members.FindForUpdateAsync(command.MemberId, cancellationToken)
    ?? throw new EntityNotFoundException(nameof(Member));

// Operations for the same member wait for the lock, so no other operation adds a reservation between the count and the addition
if (await reservations.CountActiveAsync(member.Id, cancellationToken) >= 5)
{
    throw new DomainException(Error.Validation("You can have up to 5 reservations."));
}

reservations.Add(new Reservation(member.Id, command.BookId));
```

`FindForUpdateAsync` works as follows.

- It can only run within a transaction. Calling it outside a transaction throws `InvalidOperationException`. Make the commands that use it implement `ITransactionalCommand` ([Explicit transactions](../04-application/02-pipeline-and-transactions.md#explicit-transactions)).
- If another transaction has locked the same aggregate, it waits until that transaction ends, and returns the latest state in the database. If the aggregate no longer satisfies the condition after the wait, it returns `null`.
- Only the row of the aggregate root is locked. Child entities are loaded with `AggregateQuery`, and their rows are not locked.
- Lock the aggregate before loading it. If you try to lock an aggregate that has already been loaded in the same `DbContext`, such as with `FindAsync`, or that has already been locked, it throws `InvalidOperationException`. This is because the values of entities that have already been loaded are not overwritten by the results of the query after locking.
- If more than one aggregate satisfies the condition, it throws `InvalidOperationException`.

#### Choosing between optimistic concurrency control and locking

Concurrent updates of an aggregate can be detected with optimistic concurrency control based on `Version` ([Optimistic concurrency control](01-dbcontext.md#optimistic-concurrency-control)).
Use optimistic concurrency control first, and use `FindForUpdateAsync` where it is not sufficient.

| Situation | Approach |
|---|---|
| Updating one aggregate | Optimistic concurrency control. Add [`IRetryOnConflict`](../04-application/02-pipeline-and-transactions.md#retrying-on-conflict) to a Command that can simply reload and try again |
| Counting before adding, such as "up to 5 reservations per member" | Lock the parent aggregate, such as the member, with `FindForUpdateAsync`. Optimistic concurrency control cannot prevent this case, because only adding new rows does not cause a conflict |
| Updates of the same aggregate conflict frequently, and retries increase | `FindForUpdateAsync` |
| A retry would call an external API twice | Lock with `FindForUpdateAsync`, and then call the external API |

#### Things to note when locking

- Use `FindForUpdateAsync` in all operations that use the same aggregate. `FindAsync` does not wait for the lock, so operations that load the aggregate with `FindAsync` are not run one at a time.
- Do not load only a child entity first without loading its aggregate root. In this case, no exception is thrown, and the old values of the child entity remain.
- When Commands are executed one after another in the same scope, the aggregates loaded by the previous Command remain in the `DbContext`. To execute a Command that locks the same aggregate, such as from an after-commit domain event handler, use `IIsolatedRequestExecutor` ([Executing a command in a separate scope](../04-application/02-pipeline-and-transactions.md#executing-a-command-in-a-separate-scope)).
- The lock is held until the transaction is committed or rolled back. If you call an external API after locking, other operations also wait while you wait for its response. Keep the time during which the lock is held short.
- When locking more than one aggregate, use the same order (such as ascending order of ID) in all operations. If the order differs, a deadlock occurs, in which the operations wait for each other's locks, and the database makes one of them fail.
- In PostgreSQL, when another transaction adds a row that references the locked row with a foreign key, it also waits until the lock is released.
- The maximum time to wait for a lock depends on the settings of the database and the connection.

#### Supported databases

| Database | How the row is locked |
|---|---|
| PostgreSQL | `FOR UPDATE` |
| SQL Server | `WITH (UPDLOCK, ROWLOCK)`. All columns are selected so that the row itself is locked |
| SQLite | No lock clause is added. SQLite has no row locks and allows only one write transaction at a time |

In PostgreSQL and SQL Server, if the aggregate root is the base type of a TPC inheritance hierarchy that is mapped to multiple tables, an exception is thrown because a row lock cannot be added.

In SQLite, do not use a deferred transaction started with `BeginTransaction(deferred: true)`.
It does not make other transactions wait until the first write, so operations are not run one at a time even with `FindForUpdateAsync`.
The transactions that EF Core starts by default are not deferred.

For other databases, `NotSupportedException` is thrown.
To use one of them, override `AddRowLock` in a common base class of your repositories.
The argument is a `SELECT` statement that gets the ID of the aggregate root.
Return SQL that returns the locked row. If it returns no rows, `FindForUpdateAsync` returns `null`.

```csharp
protected override string AddRowLock(string selectSql) => selectSql + " FOR UPDATE";
```

> [!WARNING]
> Use READ COMMITTED as the isolation level of the transaction, so that each query reads the latest committed data.
> With REPEATABLE READ, the default of MySQL, a query after locking may still return the old values from before waiting for the lock.

#### Locking a row in another table

To lock a row in a table that is not an aggregate, execute SQL inside `ExecuteImmediateAsync`.
If you run a command directly on the connection obtained with `Database.GetDbConnection()`, no error occurs even outside a transaction, and the lock is released immediately ([DFR0020](../../analyzers/DFR0020.md)).

```csharp
public Task LockUserAsync(Guid userId, CancellationToken cancellationToken) =>
    ExecuteImmediateAsync(
        ct => DbContext.Database.ExecuteSqlAsync($"SELECT 1 FROM users WHERE id = {userId} FOR UPDATE", ct),
        cancellationToken);
```

### Executing immediate operations

Call operations that run against the database immediately, such as `ExecuteUpdateAsync`, `ExecuteDeleteAsync`, and `Database.ExecuteSqlAsync`, inside the lambda passed to `ExecuteImmediateAsync` ([DFR0020](../../analyzers/DFR0020.md)).

```csharp
public Task<int> DeleteExpiredAsync(DateOnly today, CancellationToken cancellationToken) =>
    ExecuteImmediateAsync(ct => Set.Where(x => x.HoldUntil < today).ExecuteDeleteAsync(ct), cancellationToken);
```

`ExecuteImmediateAsync` works as follows.

- It can only run within a transaction. Calling it outside a transaction throws `InvalidOperationException`. Make the commands that use it implement `ITransactionalCommand` ([Explicit transactions](../04-application/02-pipeline-and-transactions.md#explicit-transactions)).
- Before the operation, it saves the pending tracked changes. `UpdatedAt` and `Version` are updated, and optimistic concurrency conflicts are converted to `ConcurrencyConflictOccurredException`, in the same way as a normal save. If the command fails, the saved changes are rolled back with the transaction. However, for an `ISaveChangesOnFailure` command, when the save after the handler throws a `DomainException` succeeds, the data written by this save is also committed.
- This save does not call before-commit domain event handlers. The recorded events are dispatched by the save at the end of the command.

Note the following points.

- The result of the operation is not reflected in tracked entities.
- An `ExecuteUpdate` on an aggregate table does not update `UpdatedAt` or `Version`. Set them yourself with `SetProperty` if needed.
- If the same aggregate is changed again after the save, `Version` is incremented twice in one command.
- In `TransactionalTestBase`, the test transaction has already been started, so `ExecuteImmediateAsync` can be called. When an `ITransactionalCommand` executed with `ExecuteAsync` fails, the data written by immediate operations is also rolled back to the state before the execution. When the command is also an `ISaveChangesOnFailure` and the save after a `DomainException` succeeds, the data is not rolled back ([Testing](../50-testing.md#testing-handlers)).

### Adding a large number of aggregates

Aggregates added with `Add` remain in the change tracker until the command ends.
Therefore, the more aggregates one command adds, the more memory it uses.
To add a large number of aggregates, split them into pages and add each page with `AddRangeImmediateAsync`.
This method saves the given aggregates immediately and stops tracking them.

```csharp
// Repository
public Task AddPageAsync(IReadOnlyCollection<Notification> notifications, CancellationToken cancellationToken) =>
    AddRangeImmediateAsync(notifications, cancellationToken);

// Handler (the command implements ITransactionalCommand)
foreach (var page in userIds.Chunk(500))
{
    await notifications.AddPageAsync([.. page.Select(id => new Notification(id, command.Message))], cancellationToken);
}
```

`AddRangeImmediateAsync` works as follows.

- Like `ExecuteImmediateAsync`, it can only run within a transaction. The saved aggregates are rolled back under the same conditions as the changes that `ExecuteImmediateAsync` saves before its operation.
- Child entities of the added aggregates are also saved and are no longer tracked. If saving fails, the given aggregates are not tracked either.
- Other tracked entities remain tracked. If they have pending changes, the changes are saved together with the aggregates.
- If the given aggregates include one that has domain events or is already tracked, it throws `ArgumentException`. In this case, no aggregates are added. Use `Add` for aggregates whose domain events must be dispatched.
- If different instances with the same ID are given, or another instance with the same ID is already tracked, it throws `InvalidOperationException`. In this case, do not catch the exception and continue, because subsequent operations on the same `DbContext` fail. If the ID is not generated automatically, such as a product code, remove duplicates before passing the aggregates.

Changes made to the passed aggregate instances after the call are not saved.
To change them, get them again, for example with `FindAsync`.

### Things to note when implementing

- Load child entities: the default `AggregateQuery` does not load child entities. If the aggregate has child entities, override `AggregateQuery` and load them with `Include` ([DFR0015](../../analyzers/DFR0015.md)).
- Do not disable change tracking: changes to an aggregate retrieved with `AsNoTracking()` are not tracked, so they are lost without any error ([DFR0014](../../analyzers/DFR0014.md)).
- Do not call `Update` or `Attach`: entities whose ID is already assigned are treated as existing rows, and child entities may not be saved correctly ([DFR0013](../../analyzers/DFR0013.md)).
- Do not delete aggregates directly with `Remove` or `RemoveRange`: the deletion rules of the aggregate are not checked. Pass a `DeletionToken` to `Delete` ([DFR0021](../../analyzers/DFR0021.md)).
- Execute immediate operations inside `ExecuteImmediateAsync`: otherwise they run before the pending changes are saved, and outside a transaction they are committed at once ([DFR0020](../../analyzers/DFR0020.md)).

## Paging

`ToPagedListAsync` gets one page of a query and returns it as a `Pager<T>`.

```csharp
public Task<Pager<Book>> ListAsync(int pageNo, int pageSize, BookStatus? bookStatus = null, CancellationToken cancellationToken = default)
{
    var query = AggregateQuery;
    if (bookStatus.HasValue)
    {
        query = query.Where(b => b.Status == bookStatus.Value);
    }

    return query.OrderBy(b => b.Id).ToPagedListAsync(pageNo, pageSize, cancellationToken);
}
```

- Page numbers start at 1 (`IPager.StartPageNo`).
- The page number and page size are validated before the database is queried. If they are invalid, `DomainValidationException` is thrown.
- The maximum page size is 200 by default (`PagingExtensions.DefaultMaxPageSize`). You can change it with the `maxPageSize` parameter.
- If you specify a page number after the last page, an empty page is returned instead of an error. The same applies when there is no data. The `PageNo` of the returned `Pager<T>` is the specified page number.
- Specify the sort order with `OrderBy` on the caller side. Include a unique key in the sort order so that the order does not change between pages.

`Pager<T>` holds the data of the page (`Items`) as well as the total count, the total number of pages, the previous and next page numbers, and so on.

```csharp
Pager<Book> page = await books.ListAsync(pageNo: 2, pageSize: 20, cancellationToken: cancellationToken);
// page.Items, page.TotalCount, page.TotalPages, page.HasNextPage, and so on
```

## Related APIs

- <xref:D3Fragments.EFCore.RepositoryBase`2>
- <xref:D3Fragments.EFCore.RepositoryBase`3>
- @D3Fragments.EFCore.PagingExtensions
- <xref:D3Fragments.Pager`1>
- @D3Fragments.IPager
