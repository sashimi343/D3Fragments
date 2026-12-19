using D3Fragments.Application;

namespace D3Fragments.EFCore;

// 再試行するexecution strategy（EnableRetryOnFailureなど）は、strategyの外で開始したトランザクションを受け付けない。
// ITransactionalCommandのPipeline全体をstrategyで包み、一時的な障害ではトランザクションごとやり直す。
// RetryOnConflictBehaviorとCompensationBehaviorより外側で動かし、やり直す前に失敗した試行の補償処理を呼び出す
internal sealed class ExecutionStrategyBehavior<TRequest, TResponse>(
    IUnitOfWork unitOfWork)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public int Order => 50;

    public Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken) =>
        // アプリが独自のUnit of Workに置き換えた場合は、DbContextが分からないため何もしない
        request is ITransactionalCommand && unitOfWork is IExecutionStrategyRunner runner
            ? runner.ExecuteWithExecutionStrategyAsync(ct => next(ct), cancellationToken)
            : next(cancellationToken);
}

// EfUnitOfWorkのDbContextのexecution strategyで処理を実行する
internal interface IExecutionStrategyRunner
{
    Task<TResponse> ExecuteWithExecutionStrategyAsync<TResponse>(
        Func<CancellationToken, Task<TResponse>> operation,
        CancellationToken cancellationToken);
}
