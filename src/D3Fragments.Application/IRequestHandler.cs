namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">Handles a request of type <typeparamref name="TRequest"/> and produces <typeparamref name="TResponse"/>.</para>
///     <para xml:lang="ja">型<typeparamref name="TRequest"/>のリクエストを処理し、<typeparamref name="TResponse"/>を生成するハンドラーのインターフェース。</para>
/// </summary>
/// <typeparam name="TRequest">
///     <para xml:lang="en">The type of the request.</para>
///     <para xml:lang="ja">リクエストの型。</para>
/// </typeparam>
/// <typeparam name="TResponse">
///     <para xml:lang="en">The type of the response.</para>
///     <para xml:lang="ja">応答の型。</para>
/// </typeparam>
public interface IRequestHandler<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    /// <summary>
    ///     <para xml:lang="en">Handles the request asynchronously.</para>
    ///     <para xml:lang="ja">リクエストを非同期的に処理する。</para>
    /// </summary>
    /// <param name="request">
    ///     <para xml:lang="en">The request to handle.</para>
    ///     <para xml:lang="ja">処理対象のリクエスト。</para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">The cancellation token.</para>
    ///     <para xml:lang="ja">キャンセルトークン。</para>
    /// </param>
    Task<TResponse> HandleAsync(TRequest request, CancellationToken cancellationToken);
}

/// <summary>
///     <para xml:lang="en">Handles a command of type <typeparamref name="TRequest"/> that returns no response.</para>
///     <para xml:lang="ja">応答を返さない型<typeparamref name="TRequest"/>のCommandを処理するハンドラーのインターフェース。</para>
/// </summary>
/// <remarks>
///     <para xml:lang="en">A handler implements only <see cref="HandleAsync(TRequest, CancellationToken)"/>, which returns <see cref="Task"/>. This interface implements <see cref="IRequestHandler{TRequest, TResponse}"/> with <see cref="Unit"/> as the response type, so the command passes through the same pipeline behaviors as other commands.</para>
///     <para xml:lang="ja">Handlerは<see cref="Task"/>を返す<see cref="HandleAsync(TRequest, CancellationToken)"/>だけを実装する。このインターフェースは応答の型を<see cref="Unit"/>とした<see cref="IRequestHandler{TRequest, TResponse}"/>を実装するため、Commandは他のCommandと同じPipeline Behaviorを通る。</para>
/// </remarks>
/// <typeparam name="TRequest">
///     <para xml:lang="en">The type of the command.</para>
///     <para xml:lang="ja">Commandの型。</para>
/// </typeparam>
public interface IRequestHandler<in TRequest> : IRequestHandler<TRequest, Unit>
    where TRequest : ICommand
{
    /// <summary>
    ///     <para xml:lang="en">Handles the command asynchronously.</para>
    ///     <para xml:lang="ja">Commandを非同期的に処理する。</para>
    /// </summary>
    /// <param name="request">
    ///     <para xml:lang="en">The command to handle.</para>
    ///     <para xml:lang="ja">処理対象のCommand。</para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">The cancellation token.</para>
    ///     <para xml:lang="ja">キャンセルトークン。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">A task that represents the asynchronous operation.</para>
    ///     <para xml:lang="ja">非同期操作を表すタスク。</para>
    /// </returns>
    new Task HandleAsync(TRequest request, CancellationToken cancellationToken);

    async Task<Unit> IRequestHandler<TRequest, Unit>.HandleAsync(TRequest request, CancellationToken cancellationToken)
    {
        await HandleAsync(request, cancellationToken).ConfigureAwait(false);
        return Unit.Value;
    }
}
