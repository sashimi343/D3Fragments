namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">Saves the changes made by a successful request through <see cref="IUnitOfWork"/>. Does not save when the handler throws (typically a <see cref="DomainException"/> for a domain-level failure) or is canceled; in those cases the tracked changes are discarded and the exception is rethrown. For a command marked with <see cref="ISaveChangesOnFailure"/>, the changes are also saved when the handler throws a <see cref="DomainException"/>, and then the exception is rethrown. When the save itself fails, the changes are discarded and the exception of the save is thrown. Requests that implement <see cref="IQuery"/> are passed through unchanged. Any other request, including one that implements <see cref="IRequest{TResponse}"/> directly, is saved like a command so that changes are never lost silently. The cancellation token is passed to the handler, but not to the save: once the handler completes, the save is not canceled even if the caller cancels.</para>
///     <para xml:lang="ja">成功したリクエストの変更を<see cref="IUnitOfWork"/>経由で保存するPipeline Behavior。Handlerが例外を送出した場合（ドメインレベルの失敗は通常<see cref="DomainException"/>）、キャンセルされた場合は保存せず、追跡中の変更を破棄して例外を再スローする。<see cref="ISaveChangesOnFailure"/>を指定したCommandは、Handlerが<see cref="DomainException"/>をスローした場合も変更を保存してから例外を再スローする。保存そのものが失敗した場合は、変更を破棄して保存の例外をスローする。<see cref="IQuery"/>を実装したリクエストはそのまま通過させる。それ以外のリクエスト（<see cref="IRequest{TResponse}"/>を直接実装したものを含む）は、変更が黙って失われないようCommandと同様に保存する。キャンセルトークンはHandlerには渡すが、保存には渡さない。Handlerが完了した後は、呼び出し元がキャンセルしても保存は中断されない。</para>
/// </summary>
public sealed class UnitOfWorkBehavior<TRequest, TResponse>(
    IUnitOfWork unitOfWork)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    /// <inheritdoc />
    public int Order => 300;

    /// <inheritdoc />
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is IQuery)
        {
            return await next(cancellationToken).ConfigureAwait(false);
        }

        TResponse response;
        try
        {
            response = await next(cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException exception) when (request is ISaveChangesOnFailure)
        {
            await SaveChangesAsync().ConfigureAwait(false);
            // TransactionBehaviorとRetryOnConflictBehaviorが、保存できた失敗かを判断できるよう記録する
            SavedFailures.Add(unitOfWork, exception);
            throw;
        }
        catch
        {
            unitOfWork.DiscardChanges();
            throw;
        }

        await SaveChangesAsync().ConfigureAwait(false);
        return response;
    }

    // Handlerの完了時点で業務上の結果は確定しているため、保存は呼び出し元にキャンセルさせない
    private async Task SaveChangesAsync()
    {
        try
        {
            await unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            unitOfWork.DiscardChanges();
            throw;
        }
    }
}
