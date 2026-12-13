# Pipeline and transactions

`IRequestExecutor` executes a handler wrapped in pipeline behaviors.
Pipeline behaviors take care of processing common to all requests, such as saving changes and managing transactions.

## Built-in pipeline behaviors

`AddD3FragmentsApplication` registers the following three pipeline behaviors.

| Behavior | `Order` | Processing |
|---|---:|---|
| `RetryOnConflictBehavior` | 100 | For Commands that implement `IRetryOnConflict`, executes them again when saving causes a conflict |
| `TransactionBehavior` | 200 | For Commands that implement `ITransactionalCommand`, wraps the entire handler execution in an explicit database transaction |
| `UnitOfWorkBehavior` | 300 | For requests other than Queries, saves the changes when the handler completes successfully. Discards the changes if an exception is thrown (except for `ISaveChangesOnFailure`) |

Behaviors with a smaller `Order` run further out.
Therefore, for a Command that uses `TransactionBehavior`, the save performed by `UnitOfWorkBehavior` is also included in the transaction.
`RetryOnConflictBehavior` runs outside the transaction, so it can execute the whole transaction again.

## Saving changes

`UnitOfWorkBehavior` calls `IUnitOfWork.SaveChangesAsync` once after the handler completes successfully.
If the handler throws an exception or the operation is canceled, it discards the changes without saving and rethrows the exception as is.
If the save itself fails, it also discards the changes and throws the exception raised by the save.
If the handler returns a failed `Result`, the handler is treated as having completed successfully, and the changes are saved.
For a Command that should keep its changes even when it fails, you can declare it on the type as described in [Saving changes even on failure](#saving-changes-even-on-failure).

The caller's `CancellationToken` is passed to the handler, but not to the save.
Once the handler completes successfully, the business result is determined, so the save is not interrupted even if the caller cancels afterward (for example, when the client disconnects).
For example, if the handler updates an external API and only the save is then canceled, the external system and the database become inconsistent.
Before-commit domain event handlers are called as part of the save, so they receive `CancellationToken.None`.

This single save is enough for most Commands,
because `SaveChangesAsync` on its own runs as a single transaction.

## Explicit transactions

If you need to start a transaction before the handler runs (for example, to take row locks), add `ITransactionalCommand` to the Command.

```csharp
// Reserve a seat after locking its row
public sealed record ReserveSeatCommand(UuidV7 SeatId, UuidV7 MemberId)
    : ICommand<UuidV7>, ITransactionalCommand;
```

`TransactionBehavior` runs the rest of the pipeline inside `IUnitOfWork.ExecuteInTransactionAsync`.
If no exception is thrown, it commits; if one is thrown, it rolls back. However, for an `ISaveChangesOnFailure` Command, it commits when the save after a `DomainException` succeeds (see [Saving changes even on failure](#saving-changes-even-on-failure)).
As with the save, the commit is not interrupted by the caller's cancellation.

Commands that use a repository's `ExecuteImmediateAsync` (immediate operations such as `ExecuteUpdate`, `ExecuteDelete`, and `ExecuteSql*`) also need `ITransactionalCommand` ([Executing immediate operations](../05-efcore/02-repositories.md#executing-immediate-operations)).

## Saving changes even on failure

Sometimes you want to keep the changes made so far even when the handler fails.
For example, you count the wrong attempts at a confirmation code and lock the account when the count exceeds a limit.
If the count of wrong attempts is not saved, the code can be tried any number of times.
Add `ISaveChangesOnFailure` to such a Command.

```csharp
public sealed record VerifyEmailCodeCommand(UuidV7 AccountId, string Code)
    : ICommand, ISaveChangesOnFailure;

public sealed class VerifyEmailCodeCommandHandler(IAccountRepository accounts)
    : IRequestHandler<VerifyEmailCodeCommand>
{
    public async Task HandleAsync(VerifyEmailCodeCommand request, CancellationToken cancellationToken)
    {
        Account account = await accounts.FindOrThrowAsync(request.AccountId, cancellationToken);
        // If the code is wrong, increments the count of wrong attempts and then throws a DomainException
        account.VerifyEmailCode(request.Code);
    }
}
```

A Command with `ISaveChangesOnFailure` works as follows.

- When the handler throws a `DomainException`, the changes are saved, and then the same exception is rethrown. The caller sees the failure, and `TryExecuteAsync` returns a failed `Result`
- When an exception other than `DomainException` (an unexpected fault) is thrown, the changes are discarded as usual
- When the Command is also an `ITransactionalCommand`, the changes are saved and the transaction is committed, and then the exception is rethrown
- When the save itself fails (a conflict, or an exception from a before-commit domain event handler), the changes are discarded and the exception raised by the save is thrown. For an `ITransactionalCommand`, the transaction is rolled back. The `DomainException` thrown by the handler does not reach the caller
- The domain events of the saved changes are dispatched in the same way as when the handler succeeds

All changes made before the exception is thrown are saved.
Make the changes that should not be kept on failure only after you have determined whether the operation fails.

## Retrying on conflict

When the same aggregate is updated concurrently, the one saved later fails with an optimistic concurrency conflict (see [Optimistic concurrency control](../05-efcore/01-dbcontext.md#optimistic-concurrency-control)).
Add `IRetryOnConflict` to a Command that can simply reload the latest state and try again, such as recording failed sign-in attempts.

```csharp
// Even if points are added to the same member concurrently, reloads the latest points and adds them again
public sealed record AddPointsCommand(UuidV7 MemberId, int Points)
    : ICommand, IRetryOnConflict;
```

A Command with `IRetryOnConflict` works as follows.

- When `ConcurrencyConflictOccurredException` is thrown because of a conflict on save, the changes are discarded, and the rest of the pipeline (the transaction, the handler, and the save) is executed again. The handler reloads the aggregates from the database
- A warning is logged for each retry
- The retry starts immediately, without waiting
- When the conflict still occurs after the maximum number of retries (3 by default), the last `ConcurrencyConflictOccurredException` is thrown as is
- Only conflicts that the Unit of Work detects on save are retried. A `ConflictOccurredException` thrown explicitly by the application and other exceptions are not retried
- When the Command is also an `ISaveChangesOnFailure`, a conflict in the save on failure is also retried. A `ConcurrencyConflictOccurredException` thrown by the handler (for example, one propagated from a Command executed in a separate scope) is not retried, because the changes have already been saved

> [!WARNING]
> A retry also executes the handler and the before-commit domain event handlers again.
> If you add `IRetryOnConflict` to a Command whose handler calls an external API (sending email, payment, and so on), the external API is called again on each retry.
> Perform processing that affects anything outside the database in after-commit domain event handlers. After-commit handlers are called only once, after the commit succeeds.

The same handler instance and scoped services are used across retries.
If a handler or service holds state in its fields, the retry starts with the state left by the previous execution.

If you implement `IUnitOfWork` yourself, throw `ConcurrencyConflictOccurredException` on a conflict on save.
Throwing `ConflictOccurredException` does not trigger a retry.

You can change the maximum number of retries and the log event ID with `D3FragmentsApplicationOptions`.

| Property | Default | Description |
|---|---|---|
| `MaxConflictRetryCount` | 3 | The maximum number of retries, not including the first execution. 0 disables the retry |
| `ConflictRetriedEventId` | 1003 | The event ID of the warning log written on each retry |

```csharp
builder.Services.AddD3FragmentsApplication(
    [typeof(AddPointsCommand).Assembly],
    options => options.MaxConflictRetryCount = 5);
```

## Executing a command in a separate scope

One call to `IRequestExecutor` is one unit of saving.
If the handler throws an exception, all changes of that Command are discarded.
Execute processing like the following in a scope separate from the caller by using `IIsolatedRequestExecutor<TRequest, TResponse>`:

- A preprocessing step that must be committed in a separate transaction before the main processing
- A record that must remain even if the main processing fails (such as a record of an attempt to call an external API)

`IIsolatedRequestExecutor` creates a new dependency injection scope and executes the request with the `IRequestExecutor` of that scope.
Because the `DbContext` and `IUnitOfWork` are different instances from the caller's, the request is saved and committed independently of the caller.
The pipeline behaviors and the dispatch of domain events work the same as in a normal execution.
Because it inherits `IRequestExecutor`, `TryExecuteAsync` is also available.

```csharp
public sealed class ChangePlanCommandHandler(
    IIsolatedRequestExecutor<StartPaymentAttemptCommand, UuidV7> startAttempt,
    IPaymentAttemptRepository attempts,
    IPaymentGateway paymentGateway)
    : IRequestHandler<ChangePlanCommand, Result>
{
    public async Task<Result> HandleAsync(ChangePlanCommand request, CancellationToken cancellationToken)
    {
        // Commit the attempt record before calling the external API. It remains even if the main processing fails later
        UuidV7 attemptId = await startAttempt.ExecuteAsync(new StartPaymentAttemptCommand(request.SubscriptionId), cancellationToken);

        await paymentGateway.ChangePlanAsync(request.SubscriptionId, request.Plan, cancellationToken);

        // Complete the attempt in the same transaction as the main changes
        PaymentAttempt attempt = await attempts.FindOrThrowAsync(attemptId, cancellationToken);
        attempt.Complete();
        // The main changes
        return Result.Success();
    }
}
```

In this example, if saving or committing the main changes fails, the attempt record remains incomplete.
By detecting attempt records that remain incomplete, you can notice inconsistencies between the external API and the database.

When executing in a separate scope, note the following:

- Do not execute a Command with `IRequestExecutor` from a command handler or a before-commit domain event handler ([DFR0018](../../analyzers/DFR0018.md)). Because they share the `DbContext`, saving the inner Command also saves the changes that the caller has not saved yet. After-commit handlers can use `IRequestExecutor`, because the commit has already completed
- Do not execute a Command from a query handler ([DFR0019](../../analyzers/DFR0019.md))
- The inner Command cannot see rows that the caller has not committed yet. Inserting a row with a foreign key to such a row causes a constraint violation or waits for the lock to be released indefinitely
- If the inner Command updates a row locked by the caller's transaction, the inner Command waits indefinitely (the caller waits for the inner Command to complete, so neither proceeds). The library cannot detect this
- The state held by scoped services (such as caches) is not carried over to the new scope. `IHttpContextAccessor` returns the same `HttpContext` in the new scope
- One request uses two database connections. Be careful about the upper limit of the connection pool
- In unit tests of a handler, replace `IIsolatedRequestExecutor` with a spy and verify that it was called and the content of the request. This is because the request runs on a connection other than the `DbContext` of `TransactionalTestBase` and is not rolled back by the test

## Adding your own pipeline behavior

Add common processing such as logging by implementing `IPipelineBehavior<TRequest, TResponse>`.

```csharp
public sealed class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public int Order => 50;

    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        logger.LogInformation("Executing {Request}", typeof(TRequest).Name);
        var response = await next(cancellationToken);
        logger.LogInformation("Executed {Request}", typeof(TRequest).Name);
        return response;
    }
}
```

```csharp
builder.Services.AddScoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
```

The execution order is determined by the `Order` value, not by the DI registration order.
In the example above, `Order` is 50, so the behavior runs outside the built-in behaviors.
If you set `Order` between 100 and 200, the behavior runs inside `RetryOnConflictBehavior`, so it runs again on each retry.

Calling `next` runs the next step of the pipeline (the next behavior or the handler).

To branch on whether a request is a command, use `request is IBaseCommand`.
Only commands with no response implement `ICommand`, so a command with a response (`ICommand<TResponse>`) does not match `request is ICommand`.

## Related APIs

- <xref:D3Fragments.Application.IPipelineBehavior`2>
- <xref:D3Fragments.Application.UnitOfWorkBehavior`2>
- <xref:D3Fragments.Application.TransactionBehavior`2>
- <xref:D3Fragments.Application.RetryOnConflictBehavior`2>
- @D3Fragments.Application.ITransactionalCommand
- @D3Fragments.Application.ISaveChangesOnFailure
- @D3Fragments.Application.IRetryOnConflict
- @D3Fragments.ConcurrencyConflictOccurredException
- @D3Fragments.Application.D3FragmentsApplicationOptions
- @D3Fragments.Application.IBaseCommand
- @D3Fragments.Application.IUnitOfWork
- <xref:D3Fragments.Application.IIsolatedRequestExecutor`2>
