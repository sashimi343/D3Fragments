using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">Executes a command marked with <see cref="IRetryOnConflict"/> again when it throws a <see cref="ConcurrencyConflictOccurredException"/>, which means that saving the changes caused an optimistic concurrency conflict. Before each retry, the changes are discarded and a warning is logged with <see cref="D3FragmentsApplicationOptions.ConflictRetriedEventId"/>. When the conflict still occurs after <see cref="D3FragmentsApplicationOptions.MaxConflictRetryCount"/> retries, the last exception is thrown. Other requests and other exceptions, including a <see cref="ConflictOccurredException"/> thrown explicitly by the application, are passed through unchanged. A conflict thrown by the handler of an <see cref="ISaveChangesOnFailure"/> command is not retried either, because the changes have already been saved. Runs outside <see cref="TransactionBehavior{TRequest, TResponse}"/> so that the whole transaction is executed again.</para>
///     <para xml:lang="ja"><see cref="IRetryOnConflict"/>を指定したCommandが<see cref="ConcurrencyConflictOccurredException"/>（変更の保存で楽観ロックの競合が発生したこと）をスローした場合に、やり直すPipeline Behavior。やり直す前に変更を破棄し、<see cref="D3FragmentsApplicationOptions.ConflictRetriedEventId"/>の警告ログを出力する。<see cref="D3FragmentsApplicationOptions.MaxConflictRetryCount"/>回やり直しても競合する場合は、最後の例外をスローする。それ以外のリクエストや例外（アプリケーションが明示的にスローした<see cref="ConflictOccurredException"/>を含む）はそのまま通過させる。<see cref="ISaveChangesOnFailure"/>のCommandのHandlerがスローした競合も、変更が保存済みのためやり直さない。トランザクション全体をやり直すため、<see cref="TransactionBehavior{TRequest, TResponse}"/>の外側で動作する。</para>
/// </summary>
public sealed class RetryOnConflictBehavior<TRequest, TResponse>(
    IUnitOfWork unitOfWork,
    IOptions<D3FragmentsApplicationOptions> options,
    ILogger<RetryOnConflictBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    /// <inheritdoc />
    public int Order => 100;

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is not IRetryOnConflict)
        {
            return await next(cancellationToken).ConfigureAwait(false);
        }

        using var tracking = SavedFailures.Track(unitOfWork);
        var maxRetryCount = options.Value.MaxConflictRetryCount;
        for (var retryCount = 1; ; retryCount++)
        {
            try
            {
                return await next(cancellationToken).ConfigureAwait(false);
            }
            // ISaveChangesOnFailureで保存（Commit）済みの失敗はやり直さない。やり直すと変更が重複して保存されるため
            catch (ConcurrencyConflictOccurredException exception) when (retryCount <= maxRetryCount && !SavedFailures.Contains(unitOfWork, exception))
            {
                // 内側のBehaviorも破棄するが、やり直しが前回の状態を引き継がないことをここで保証する
                unitOfWork.DiscardChanges();

                // イベントIDをオプションで変更可能にするため、LoggerMessageのソースジェネレーター（定数のイベントIDのみ対応）は使わない
                logger.LogWarning(
                    options.Value.ConflictRetriedEventId,
                    exception,
                    "A concurrency conflict occurred while executing {RequestType}. Retrying ({RetryCount}/{MaxRetryCount}).",
                    typeof(TRequest).FullName,
                    retryCount,
                    maxRetryCount);
            }
        }
    }
}
