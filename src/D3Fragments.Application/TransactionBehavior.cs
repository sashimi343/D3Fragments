using System.Runtime.ExceptionServices;

namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">Wraps handler execution in an explicit database transaction for commands marked with <see cref="ITransactionalCommand"/> (e.g. to hold a row lock before the handler runs). Other requests are passed through unchanged. Runs outside <see cref="UnitOfWorkBehavior{TRequest, TResponse}"/> so the transaction covers that behavior's <c>SaveChangesAsync</c> call as well. Commit/rollback is decided solely by whether the pipeline threw, not by inspecting the response. As an exception, for a command also marked with <see cref="ISaveChangesOnFailure"/>, the transaction is committed when the handler throws a <see cref="DomainException"/> and <see cref="UnitOfWorkBehavior{TRequest, TResponse}"/> has saved the changes; the exception is rethrown after the commit.</para>
///     <para xml:lang="ja"><see cref="ITransactionalCommand"/>が指定されたCommand（行ロック等のためHandler実行前から明示的なトランザクションが必要な場合）について、Handler実行を明示的なDBトランザクションで囲むPipeline Behavior。それ以外のリクエストはそのまま通過させる。<see cref="UnitOfWorkBehavior{TRequest, TResponse}"/>の外側で動作し、その<c>SaveChangesAsync</c>呼び出しもトランザクションに含める。Commit/Rollbackは応答の内容を見ず、Pipelineが例外を投げたかどうかだけで決まる。例外として、<see cref="ISaveChangesOnFailure"/>も指定されたCommandでは、Handlerが<see cref="DomainException"/>をスローし、<see cref="UnitOfWorkBehavior{TRequest, TResponse}"/>が変更を保存できた場合はCommitし、Commitの後で例外を再スローする。</para>
/// </summary>
public sealed class TransactionBehavior<TRequest, TResponse>(
    IUnitOfWork unitOfWork)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    /// <inheritdoc />
    public int Order => 200;

    /// <inheritdoc />
    public Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken) =>
        request switch
        {
            ITransactionalCommand and ISaveChangesOnFailure => ExecuteCommittingSavedFailureAsync(request, next, cancellationToken),
            ITransactionalCommand => unitOfWork.ExecuteInTransactionAsync(ct => next(ct), cancellationToken),
            _ => next(cancellationToken),
        };

    private async Task<TResponse> ExecuteCommittingSavedFailureAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        using var tracking = SavedFailures.Track(request);
        ExceptionDispatchInfo? savedFailure = null;
        var response = await unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            try
            {
                return await next(ct).ConfigureAwait(false);
            }
            catch (DomainException exception) when (SavedFailures.Contains(request, exception))
            {
                // 変更は保存済みのため、例外をいったん受け止めてCommitさせ、Commitの後で再スローする
                savedFailure = ExceptionDispatchInfo.Capture(exception);
                return default!;
            }
        }, cancellationToken).ConfigureAwait(false);

        savedFailure?.Throw();
        return response;
    }
}
