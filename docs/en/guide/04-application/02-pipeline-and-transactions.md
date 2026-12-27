# Pipeline and transactions

`IRequestExecutor` executes a handler wrapped in pipeline behaviors.
Pipeline behaviors take care of processing common to all requests, such as saving changes and managing transactions.

## Built-in pipeline behaviors

`AddD3FragmentsApplication` registers the following four pipeline behaviors.

| Behavior | `Order` | Processing |
|---|---:|---|
| `RetryOnConflictBehavior` | 100 | For Commands that implement `IRetryOnConflict`, executes them again when saving causes a conflict |
| `CompensationBehavior` | 150 | When a Command fails, invokes the compensations registered through `CompensationScope` in reverse order of registration |
| `TransactionBehavior` | 200 | For Commands that implement `ITransactionalCommand`, wraps the entire handler execution in an explicit database transaction |
| `UnitOfWorkBehavior` | 300 | For requests other than Queries, saves the changes when the handler completes successfully. Discards the changes if an exception is thrown (except for `ISaveChangesOnFailure`) |

Behaviors with a smaller `Order` run further out.
Therefore, for a Command that uses `TransactionBehavior`, the save performed by `UnitOfWorkBehavior` is also included in the transaction.
`RetryOnConflictBehavior` runs outside the transaction, so it can execute the whole transaction again.
`CompensationBehavior` runs outside the transaction, so it can invoke compensations even when the commit fails. It also runs inside `RetryOnConflictBehavior`, so it can invoke compensations before a retry.

`AddD3FragmentsEFCore` also registers a behavior that runs outside these behaviors (its `Order` is 50).
This behavior lets an app that configures a retrying execution strategy execute `ITransactionalCommand` commands (see [Retrying on transient failures](#retrying-on-transient-failures)).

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
The same applies to Commands that use `AddRangeImmediateAsync`, which adds a large number of aggregates ([Adding a large number of aggregates](../05-efcore/02-repositories.md#adding-a-large-number-of-aggregates)).
It is also needed for Commands that use `FindForUpdateAsync`, which finds and locks an aggregate ([Finding and locking an aggregate](../05-efcore/02-repositories.md#finding-and-locking-an-aggregate)).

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
> Pair each external API call with a compensation as described in [Compensating external side effects](#compensating-external-side-effects), so that the updates made in a failed attempt are undone.
> Perform processing that is needed only when the commit succeeds (such as sending email) in after-commit domain event handlers. After-commit handlers are called only once, after the commit succeeds.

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

## Retrying on transient failures

How transient failures such as dropped connections are detected differs by DBMS.
Therefore, retrying on transient failures is configured with an EF Core execution strategy.
For example, with PostgreSQL (Npgsql), specify `EnableRetryOnFailure`.

```csharp
builder.Services.AddD3FragmentsEFCore<AppDbContext>(
    [typeof(Order).Assembly],
    db => db.UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure()));
```

When a retrying execution strategy is configured, commands are retried as follows.

- For a command that is not an `ITransactionalCommand`, EF Core retries each query and each `SaveChangesAsync` on its own. The handler is not executed again
- For an `ITransactionalCommand` command, the whole pipeline is executed within the execution strategy. When a transient failure occurs, the changes are discarded, the compensations are invoked, and everything from the start of the transaction to the commit (including the handler and the save) is executed again
- The number of retries, the delay between them, and the logging follow the settings of the execution strategy
- When the command is also an `IRetryOnConflict`, conflict retries are performed again up to the maximum count in every attempt that the execution strategy makes. Therefore, the handler is executed at most "(retries of the execution strategy + 1) × (`MaxConflictRetryCount` + 1)" times
- When `IUnitOfWork` is replaced with your own implementation, `ITransactionalCommand` commands are not executed within the execution strategy

When no retrying execution strategy is configured (the default), the behavior does not change.

> [!WARNING]
> A retry executes the handler and the before-commit domain event handlers again.
> When the handler calls an external API, the external API is called again on every retry.
> Pair the external API calls with compensations as described in [Compensating external side effects](#compensating-external-side-effects).
> A command executed through `IIsolatedRequestExecutor` is also executed and committed again on every retry.
> The inner command has already been committed, so compensations cannot undo it.
> Make the inner command produce the same result however many times it runs, for example by checking an idempotency key to find out whether it has already been processed (see [Executing a command in a separate scope](#executing-a-command-in-a-separate-scope)).

> [!WARNING]
> When the connection drops during the commit, it is unknown whether the commit succeeded.
> The execution strategy retries as if the commit failed, so if the commit actually succeeded, the same changes may be saved twice.
> A retry executes the command again from the handler, so the ID automatically assigned to an aggregate (`UuidV7`) changes in every attempt, and a unique constraint cannot detect the duplicate save.
> For a command that must not be saved twice, include an ID decided by the caller (an idempotency key) in the command, and check in the handler whether it has already been processed.
> For other approaches, see [Transaction commit failure and the idempotency issue](https://learn.microsoft.com/ef/core/miscellaneous/connection-resiliency#transaction-commit-failure-and-the-idempotency-issue) in the EF Core documentation.

> [!WARNING]
> When another command is executed while an `ITransactionalCommand` command is running, the inner command is not retried on its own. This is because nested EF Core execution strategies do not retry on the inner level.
>
> - When it is executed from the handler or a before-commit domain event handler, the whole outer command is retried if the exception of the transient failure in the inner command propagates to the outer command. If you catch the exception along the way and continue, no retry is performed
> - When it is executed from an after-commit domain event handler, the outer command is not retried either, because exceptions from the handler are logged and do not propagate to the caller
>
> When you implement your own `IDomainEventDispatchStrategy`, do not throw exceptions from `DispatchAfterCommitAsync`.
> If it throws an exception of a transient failure, the already committed command may be executed again and its changes may be applied twice.

## Compensating external side effects

A Command can fail after its handler has updated an external API (such as a payment service).
Changes to the database are undone by the rollback, but the update to the external API is not.
Execute such an external API call with `StepAsync` of `CompensationScope`, paired with a process that undoes the update (a compensation).

```csharp
public sealed record ChangePlanCommand(UuidV7 SubscriptionId, string Plan)
    : ICommand, ITransactionalCommand;

public sealed class ChangePlanCommandHandler(
    ISubscriptionRepository subscriptions,
    IPaymentGateway paymentGateway,
    CompensationScope compensation)
    : IRequestHandler<ChangePlanCommand>
{
    public async Task HandleAsync(ChangePlanCommand request, CancellationToken cancellationToken)
    {
        Subscription subscription = await subscriptions.FindOrThrowAsync(request.SubscriptionId, cancellationToken);

        // Change the plan at the payment service. If the Command fails, change it back to the previous plan
        await compensation.StepAsync(
            ct => paymentGateway.ChangePlanAsync(subscription.ExternalId, request.Plan, ct),
            (previous, ct) => paymentGateway.ChangePlanAsync(subscription.ExternalId, previous, ct),
            cancellationToken);

        subscription.ChangePlan(request.Plan);
    }
}
```

`AddD3FragmentsApplication` registers `CompensationScope` as a scoped service, so a handler can receive it in its constructor.
`StepAsync` works as follows:

- It executes the step (the first argument) and, when the step succeeds, registers the compensation (the second argument). It returns the result of the step
- The compensation receives the result of the step (such as the ID of the data created by the external API)
- When the step throws an exception, the compensation is not registered
- When the step returns no result, use the overload whose compensation also receives no result
- When it is called outside the execution of a request through `IRequestExecutor`, it throws `InvalidOperationException` without executing the step

`CompensationBehavior` invokes the registered compensations as follows:

- When the Command fails with an exception from the handler, a failure of the save, or a failure of the commit, it invokes the compensations in reverse order of registration, and then rethrows the original exception as is
- When the Command succeeds, it does not invoke them. It does not invoke them when an after-commit domain event handler fails, either
- It passes `CancellationToken.None` to the compensations. Compensation is not interrupted even if the caller cancels
- When a compensation throws an exception, it writes an error log and continues with the remaining compensations. The caller receives the original exception
- For an `IRetryOnConflict` Command, it invokes the compensations registered in the failed attempt before the retry. The retried attempt executes the steps again
- The compensations registered in a Command executed through `IIsolatedRequestExecutor` are invoked only when that Command fails. They are not invoked when the calling Command fails, because the inner Command has already been committed in a separate transaction

For an `ISaveChangesOnFailure` Command, when the save (commit) after a `DomainException` succeeds, the compensations are not invoked, because the changes have been committed.
To record the failure in the database while undoing the update to the external API, add `ICompensateOnSavedFailure` instead of `ISaveChangesOnFailure`.
`ICompensateOnSavedFailure` inherits `ISaveChangesOnFailure`, so the changes are saved in the same way as with `ISaveChangesOnFailure`.

```csharp
public sealed record ChargeCommand(UuidV7 OrderId)
    : ICommand, ITransactionalCommand, ICompensateOnSavedFailure;
```

> [!WARNING]
> The compensations are held only in memory. In the following cases, they are not invoked and the update to the external API remains:
>
> - When a compensation itself fails
> - When the process terminates abnormally before the compensations are invoked
> - When the step throws an exception after the external API has completed the update (such as a response timeout). The compensation is not registered. A retry by `IRetryOnConflict` can also update the external API twice
>
> If the external API supports an idempotency key (a key that prevents the same request from being processed twice), use it.
> If you need to detect such inconsistencies later, commit an attempt record before calling the external API, as described in [Executing a command in a separate scope](#executing-a-command-in-a-separate-scope).

You can change the event ID of the log written when a compensation fails with `D3FragmentsApplicationOptions`.

| Property | Default | Description |
|---|---|---|
| `CompensationFailedEventId` | 1004 | The event ID of the error log written when a compensation throws an exception |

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
If you only need to undo the update to the external API, [Compensating external side effects](#compensating-external-side-effects) is enough. Use attempt records to notice the inconsistencies that could not be compensated.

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
    public int Order => 10;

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
In the example above, `Order` is 10, so the behavior runs outside the built-in behaviors.

If behaviors that apply to the same request have the same `Order`, an `InvalidOperationException` is thrown when the request is executed, and neither the behaviors nor the handler is executed.
Registering the same behavior twice also counts as a duplicate.
The built-in behaviors use 50 (the behavior registered by `AddD3FragmentsEFCore`), 100, 150, 200, and 300, so use other values for your own behaviors.

If you set `Order` between 100 and 200, the behavior runs inside `RetryOnConflictBehavior`, so it runs again on each retry.
When a retrying execution strategy is configured, for an `ITransactionalCommand` command, a behavior whose `Order` is greater than 50 also runs again on each retry after a transient failure (see [Retrying on transient failures](#retrying-on-transient-failures)).

Calling `next` runs the next step of the pipeline (the next behavior or the handler).

To branch on whether a request is a command, use `request is IBaseCommand`.
Only commands with no response implement `ICommand`, so a command with a response (`ICommand<TResponse>`) does not match `request is ICommand`.

## Related APIs

- <xref:D3Fragments.Application.IPipelineBehavior`2>
- <xref:D3Fragments.Application.UnitOfWorkBehavior`2>
- <xref:D3Fragments.Application.TransactionBehavior`2>
- <xref:D3Fragments.Application.RetryOnConflictBehavior`2>
- <xref:D3Fragments.Application.CompensationBehavior`2>
- @D3Fragments.Application.CompensationScope
- @D3Fragments.Application.ITransactionalCommand
- @D3Fragments.Application.ISaveChangesOnFailure
- @D3Fragments.Application.IRetryOnConflict
- @D3Fragments.Application.ICompensateOnSavedFailure
- @D3Fragments.ConcurrencyConflictOccurredException
- @D3Fragments.Application.D3FragmentsApplicationOptions
- @D3Fragments.Application.IBaseCommand
- @D3Fragments.Application.IUnitOfWork
- <xref:D3Fragments.Application.IIsolatedRequestExecutor`2>
