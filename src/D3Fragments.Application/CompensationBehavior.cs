using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">Invokes the compensations registered through <see cref="CompensationScope"/> when a request fails. When an exception propagates from the rest of the pipeline (an exception from the handler, a failure of the save, or a failure of the commit), the compensations registered during this execution are invoked in reverse order of registration with <see cref="CancellationToken.None"/>, and then the original exception is rethrown. When a compensation throws, the exception is logged and the remaining compensations are still invoked. When the request succeeds, the compensations are discarded. For a command marked with <see cref="ISaveChangesOnFailure"/>, a <see cref="DomainException"/> whose changes have been saved (and committed) is not compensated, unless the command is marked with <see cref="ICompensateOnSavedFailure"/>. Runs inside <see cref="RetryOnConflictBehavior{TRequest, TResponse}"/>, so that the steps of each attempt are compensated before the request is executed again.</para>
///     <para xml:lang="ja">リクエストが失敗した場合に、<see cref="CompensationScope"/>で登録された補償処理を呼び出すPipeline Behavior。Pipelineの残りから例外が伝播した場合（Handlerの例外、保存の失敗、Commitの失敗）、この実行の間に登録された補償処理を登録の逆順に<see cref="CancellationToken.None"/>で呼び出してから、元の例外を再スローする。補償処理が例外をスローした場合はログに出力し、残りの補償処理も呼び出す。リクエストが成功した場合、補償処理は破棄する。<see cref="ISaveChangesOnFailure"/>を指定したCommandで、変更を保存（Commit）できた<see cref="DomainException"/>は補償しない。ただし、<see cref="ICompensateOnSavedFailure"/>を指定したCommandは補償する。<see cref="RetryOnConflictBehavior{TRequest, TResponse}"/>の内側で実行するため、やり直す前にその試行のステップを補償する。</para>
/// </summary>
/// <typeparam name="TRequest">
///     <para xml:lang="en">The type of the request.</para>
///     <para xml:lang="ja">リクエストの型。</para>
/// </typeparam>
/// <typeparam name="TResponse">
///     <para xml:lang="en">The type of the response.</para>
///     <para xml:lang="ja">応答の型。</para>
/// </typeparam>
/// <param name="compensationScope">
///     <para xml:lang="en">The scope in which the compensations are registered.</para>
///     <para xml:lang="ja">補償処理を登録するスコープ。</para>
/// </param>
/// <param name="unitOfWork">
///     <para xml:lang="en">The unit of work, used to determine whether the changes of a failure have been saved.</para>
///     <para xml:lang="ja">失敗の変更が保存済みかどうかを判断するために使うUnit of Work。</para>
/// </param>
/// <param name="options">
///     <para xml:lang="en">The options.</para>
///     <para xml:lang="ja">オプション。</para>
/// </param>
/// <param name="logger">
///     <para xml:lang="en">The logger used to write the failures of compensations.</para>
///     <para xml:lang="ja">補償処理の失敗を出力するロガー。</para>
/// </param>
public sealed class CompensationBehavior<TRequest, TResponse>(
    CompensationScope compensationScope,
    IUnitOfWork unitOfWork,
    IOptions<D3FragmentsApplicationOptions> options,
    ILogger<CompensationBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    /// <inheritdoc />
    public int Order => 150;

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        // 保存できた失敗かを判断するため、UnitOfWorkBehaviorの記録先を用意する
        using var tracking = SavedFailures.Track(unitOfWork);
        var start = compensationScope.Count;
        TResponse response;
        try
        {
            response = await next(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var compensations = compensationScope.TakeFrom(start);
            if (request is ICompensateOnSavedFailure || !SavedFailures.Contains(unitOfWork, exception))
            {
                await CompensateAsync(compensations).ConfigureAwait(false);
            }

            throw;
        }

        compensationScope.TakeFrom(start);
        return response;
    }

    private async Task CompensateAsync(List<Func<CancellationToken, Task>> compensations)
    {
        for (var i = compensations.Count - 1; i >= 0; i--)
        {
            try
            {
                // 失敗した処理の後始末のため、呼び出し元にキャンセルさせない
                await compensations[i](CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // 元の例外を呼び出し元に伝えるため、補償処理の例外はログに出力して残りの補償処理を続ける
                // イベントIDをオプションで変更可能にするため、LoggerMessageのソースジェネレーター（定数のイベントIDのみ対応）は使わない
                logger.LogError(
                    options.Value.CompensationFailedEventId,
                    exception,
                    "A compensation failed while executing {RequestType}. The side effect of the step may remain.",
                    typeof(TRequest).FullName);
            }
        }
    }
}
