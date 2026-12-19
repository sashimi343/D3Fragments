# Testing

This page describes a testing strategy for applications that use D3Fragments and how to use the testing packages.

## Packages

| Package | Contents | Main dependencies |
|---|---|---|
| `Sashimi343.D3Fragments.Testing` | `ResultAssert`, `DomainEventAssert`, `DomainEventExtensions`, `SpyDomainEventDispatcher`, `TestData`, `TestTime` | xunit.v3.assert, Microsoft.Extensions.TimeProvider.Testing |
| `Sashimi343.D3Fragments.Testing.EFCore` | `DatabaseContainerFixture`, `TransactionalTestBase` | Sashimi343.D3Fragments.EFCore, Testcontainers, xunit.v3.extensibility.core |

Reference DBMS-specific packages (such as `Testcontainers.PostgreSql` and `Npgsql.EntityFrameworkCore.PostgreSQL`) from the application's test projects.

## Testing strategy by layer

| Target | Approach | Packages |
|---|---|---|
| Domain (aggregates, value objects, domain rules) | Unit tests without a database | Testing |
| Handlers (Commands and Queries) | A real database, with the transaction rolled back after each test | Testing, Testing.EFCore |
| Repositories | A real database, with the transaction rolled back after each test | Testing, Testing.EFCore |
| E2E | Keep the number small | As needed |

- Repositories also implement complex reads, so do not create fakes for them. Handler tests also use the real repositories against a real database.
- Only one database container is started for the whole test assembly. The cost per test is just starting and rolling back a transaction.
- For domain events, verify only that they were raised. Verify domain event handlers in separate tests ([Testing domain event handlers](#testing-domain-event-handlers)).

### Example test project structure

```text
Xxx.Domain.Tests         → Xxx.Domain, Sashimi343.D3Fragments.Testing
Xxx.Application.Tests    → Xxx.Tests.Helpers
Xxx.Infrastructure.Tests → Xxx.Tests.Helpers
Xxx.Tests.Helpers        → Xxx.Infrastructure, Sashimi343.D3Fragments.Testing.EFCore, Testcontainers.PostgreSql, etc.
                           (contains the fixture and test data helpers)
```

Because handler tests use a real database, `Xxx.Application.Tests` depends on `Xxx.Infrastructure`.
This differs from the dependency direction of the production code, but it is acceptable for tests.

## Setup

### 1. Define a fixture

Derive from `DatabaseContainerFixture<TDbContext>` and define how to create the database container and the `DbContext`.

```csharp
public sealed class AppDbFixture : DatabaseContainerFixture<AppDbContext>
{
    protected override IDatabaseContainer CreateContainer() =>
        new PostgreSqlBuilder("postgres:18-alpine").Build();

    public override AppDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ConnectionString)
            .UseD3Fragments([typeof(Order).Assembly])
            .Options);
}
```

By default, the schema is created with `EnsureCreatedAsync`.
To apply migrations instead, override `InitializeDatabaseAsync`.

### 2. Register it as an assembly fixture

Write this in any one file in the test project.
This makes the container start only once for the whole test assembly.

```csharp
[assembly: AssemblyFixture(typeof(AppDbFixture))]
```

### 3. Create a base class for your application (optional)

```csharp
public abstract class AppDbTestBase(AppDbFixture fixture)
    : TransactionalTestBase<AppDbContext, AppDbFixture>(fixture);
```

## Testing handlers

```csharp
public sealed class PlaceOrderHandlerTests(AppDbFixture fixture) : AppDbTestBase(fixture)
{
    [Fact]
    public async Task CanPlaceOrder()
    {
        var customer = CustomerTestFactory.Create();
        await SeedAsync(customer);
        var handler = new PlaceOrderHandler(new OrderRepository(DbContext), new CustomerRepository(DbContext));

        var orderId = await ExecuteAsync(handler, new PlaceOrderCommand(customer.Id));

        await AssertEntityExistsAsync<Order>(x => x.Id == orderId);
        DomainEventAssert.Raised<OrderPlaced>(DispatchedEvents);
    }
}
```

- Always create repositories by passing `DbContext`. Other `DbContext` instances cannot see the data inside the transaction.
- `ExecuteAsync` runs the handler through the same `RetryOnConflictBehavior`, `CompensationBehavior`, `TransactionBehavior` and `UnitOfWorkBehavior` as in production, and returns the handler's response. Pipeline behaviors defined in the application are not applied.
- The changes of a Command are saved when the handler succeeds, and discarded when it throws an exception (except for a `DomainException` of an `ISaveChangesOnFailure`). An `IRetryOnConflict` is retried up to the default number of times on a conflict on save. For an `ITransactionalCommand`, data written to the database during the handler (such as by `ExecuteImmediateAsync`) is also rolled back to the state before the execution. In both cases, the change tracker is cleared after the execution.
- The raised domain events are recorded in `DispatchedEvents`.
- A new transaction cannot be started inside the test transaction, so an `ITransactionalCommand` is executed after creating a savepoint, and is rolled back to the savepoint when it fails (unless it is an `ISaveChangesOnFailure` and the save after a `DomainException` succeeds). SQL Server's MARS (Multiple Active Result Sets) cannot be used together with savepoints, so do not enable MARS on the test connection.
- A retrying execution strategy (such as `EnableRetryOnFailure`) cannot be used together with the test transaction. With a `DbContext` that has a retrying execution strategy, running a query inside a transaction started outside the execution strategy (the test transaction) throws `InvalidOperationException`. Do not configure a retrying execution strategy in `CreateDbContext` of the fixture. Therefore, retrying on transient failures cannot be verified with `TransactionalTestBase`.
- If a handler needs `IUnitOfWork`, pass the base class's `UnitOfWork` property.
- If a handler needs `CompensationScope`, pass the base class's `Compensation` property. When the Command fails, the registered compensations are invoked as in production. By replacing the external API with a fake, you can verify that the compensations are invoked.
- To verify the saved state in detail, retrieve it again through a repository. After `ExecuteAsync`, the change tracker has been cleared, so the data is read from the database.

### Testing failures

For cases where the handler throws a `DomainException`, receive it as a failed `Result` with `TryExecuteAsync` and verify it.

```csharp
[Fact]
public async Task SuspendedCustomerCannotPlaceOrder()
{
    var customer = CustomerTestFactory.CreateSuspended();
    await SeedAsync(customer);
    var handler = new PlaceOrderHandler(new OrderRepository(DbContext), new CustomerRepository(DbContext));

    var result = await TryExecuteAsync(handler, new PlaceOrderCommand(customer.Id));

    ResultAssert.HasError(result, ErrorType.Conflict);
    await AssertEntityNotExistsAsync<Order>(x => x.CustomerId == customer.Id);
}
```

- The changes are discarded in the same way as `ExecuteAsync`.
- Exceptions other than `DomainException` are thrown as they are.
- For a Command without a response, `TryExecuteAsync` returns `Result`.

## Testing domain event handlers

### Before-commit handlers

Pass the handler and the event to `HandleEventAsync`.
After invoking the handler, it saves with `UnitOfWork.SaveChangesAsync` and clears the change tracker.
As in production, `CancellationToken.None` is passed to the handler's `cancellationToken`.
If the handler or the save throws an exception, it discards the changes, rolls back the data that the handler wrote to the database, and then throws the exception.

```csharp
[Fact]
public async Task MemberWithOverdueReturnIsSuspended()
{
    var member = MemberTestFactory.Create();
    await SeedAsync(member);
    var handler = new SuspendMemberOnOverdueReturnHandler(new MemberRepository(DbContext));

    await HandleEventAsync(handler, BookReturnedDomainEventTestFactory.CreateOverdue(member.Id));

    Member saved = await new MemberRepository(DbContext).FindOrThrowAsync(member.Id, TestContext.Current.CancellationToken);
    Assert.True(saved.IsLoanSuspended);
}
```

Events raised by the aggregates that the handler changed are recorded in `DispatchedEvents`.
The handlers of those events are not invoked.

### After-commit handlers

After-commit handlers do not save changes, so call `HandleAsync` directly.
If the handler executes a Command, replace `IRequestExecutor` with a spy and verify that it was called and the content of the request.

## Testing the domain

Do not use a database.
Verify the domain events recorded by an aggregate by passing the aggregate to `DomainEventAssert`.

```csharp
[Fact]
public void CancelingAnOrderRaisesAnEvent()
{
    var order = OrderTestFactory.CreatePlaced();

    order.Cancel(TestTime.Now);

    DomainEventAssert.Raised<OrderCanceled>(order);
}

[Fact]
public void EmptyTitleIsAValidationError()
{
    var result = BookTitle.TryCreate("");

    ResultAssert.HasError(result, ErrorType.Validation);
}
```

To exclude the events raised while arranging the test from the verification, take them out and discard them with `PopDomainEvents` before the action.
`DomainEventAssert.Raised` verifies that there is exactly one matching event, so it fails when multiple events of the same type are raised.
In that case, verify the return value of `PopDomainEvents` directly.

```csharp
[Fact]
public void ChangingQuantityTwiceRaisesTwoEvents()
{
    var order = OrderTestFactory.CreatePlaced();
    order.PopDomainEvents(); // exclude the event raised when the order was placed

    order.ChangeQuantity(2);
    order.ChangeQuantity(3);

    var events = order.PopDomainEvents();
    Assert.Equal(2, events.Count);
    Assert.All(events, e => Assert.IsType<OrderQuantityChanged>(e));
}
```

## Preparing test data

How to create test data differs from domain to domain, so create a generation helper (Object Mother) for each aggregate in the application.
Follow these conventions.

1. Create an `XxxTestFactory` for each aggregate. Make all parameters optional with reasonable defaults. In tests, specify only the values relevant to what is being verified.
2. Create objects with their related aggregates and entities already connected, so that they can be registered with a single `SeedAsync` call.
3. Generate values with unique constraints with `TestData.Unique("DEV")` (`DEV-1`, `DEV-2`, ...). This prevents collisions between tests running in parallel.
4. Use `TestTime.Now` for times that have business meaning (such as the order time). Where a `TimeProvider` is needed, pass `TestTime.CreateProvider()`. `CreatedAt` / `UpdatedAt` are recorded automatically from the system time and cannot be fixed. To verify them, check a range (`Assert.InRange`).
5. Create aggregates in specific states (canceled, returned, and so on) with methods such as `CreateCanceled()` that call the domain methods in order. Do not rewrite internal state with reflection, because you would end up testing with data that violates the invariants.

```csharp
public static class OrderTestFactory
{
    public static Order CreatePlaced(Customer? customer = null, int quantity = 1) =>
        Order.Place(customer ?? CustomerTestFactory.Create(), quantity, TestTime.Now);

    public static Order CreateCanceled(Customer? customer = null)
    {
        var order = CreatePlaced(customer);
        order.Cancel(TestTime.Now);
        return order;
    }
}
```

`SeedAsync` accepts entities of different types together.
Domain events recorded by the registered entities are discarded without being dispatched (because the entities are treated as existing data).

```csharp
await SeedAsync(customer, product, order);
await SeedAsync(orders); // An IEnumerable can be passed as is
```

## Notes on xUnit v3

- Test projects need `<OutputType>Exe</OutputType>`.
- `dotnet test` runs on the Microsoft Testing Platform. Add the following to `global.json`:

  ```json
  "test": { "runner": "Microsoft.Testing.Platform" }
  ```

- Methods that take a `CancellationToken` must be passed `TestContext.Current.CancellationToken`. Otherwise, the `xUnit1051` analyzer warns, and the build fails if `TreatWarningsAsErrors` is enabled.
- `InitializeAsync` / `DisposeAsync` of `IAsyncLifetime` return `ValueTask`.

## Related APIs

- @D3Fragments.Testing.ResultAssert
- @D3Fragments.Testing.DomainEventAssert
- @D3Fragments.Testing.DomainEventExtensions
- @D3Fragments.Testing.TestData
- @D3Fragments.Testing.TestTime
- <xref:D3Fragments.Testing.EFCore.DatabaseContainerFixture`1>
- <xref:D3Fragments.Testing.EFCore.TransactionalTestBase`2>
