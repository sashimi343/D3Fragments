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
