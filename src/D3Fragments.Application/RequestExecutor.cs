using System.Globalization;

using D3Fragments.Application.Resources;

namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">The single open-generic <see cref="IRequestExecutor{TRequest, TResponse}"/> implementation used for every request type. No per-request executor is needed.</para>
///     <para xml:lang="ja">全リクエスト型に対して共通で使われる、open genericな唯一の<see cref="IRequestExecutor{TRequest, TResponse}"/>実装。リクエストごとに個別のExecutorを用意する必要はない。</para>
/// </summary>
/// <typeparam name="TRequest">
///     <para xml:lang="en">The type of the request.</para>
///     <para xml:lang="ja">リクエストの型。</para>
/// </typeparam>
/// <typeparam name="TResponse">
///     <para xml:lang="en">The type of the response.</para>
///     <para xml:lang="ja">応答の型。</para>
/// </typeparam>
public sealed class RequestExecutor<TRequest, TResponse>(
    IRequestHandler<TRequest, TResponse> handler,
    IEnumerable<IPipelineBehavior<TRequest, TResponse>> behaviors)
    : IRequestExecutor<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">
    ///     <para xml:lang="en">Thrown when two or more pipeline behaviors that apply to the request have the same <see cref="IPipelineBehavior{TRequest, TResponse}.Order"/> value. Neither the behaviors nor the handler is executed.</para>
    ///     <para xml:lang="ja">リクエストに適用されるPipeline Behaviorの中に、<see cref="IPipelineBehavior{TRequest, TResponse}.Order"/>の値が同じものが複数ある場合にスローされる。BehaviorもHandlerも実行されない。</para>
    /// </exception>
    public Task<TResponse> ExecuteAsync(TRequest request, CancellationToken cancellationToken)
    {
        RequestHandlerDelegate<TResponse> next = ct => handler.HandleAsync(request, ct);

        IPipelineBehavior<TRequest, TResponse>? inner = null;
        foreach (var behavior in behaviors.OrderByDescending(x => x.Order))
        {
            // Orderの降順に並んでいるため、重複は隣同士の比較だけで検出できる
            if (inner?.Order == behavior.Order)
            {
                throw CreateDuplicateOrderException(behavior.Order);
            }

            var current = next;
            next = ct => behavior.HandleAsync(request, current, ct);
            inner = behavior;
        }

        return next(cancellationToken);
    }

    private InvalidOperationException CreateDuplicateOrderException(int order) =>
        new(string.Format(
            CultureInfo.CurrentCulture,
            ExceptionMessages.InvalidOperationException_DuplicatePipelineBehaviorOrder,
            typeof(TRequest),
            order,
            string.Join(", ", behaviors.Where(x => x.Order == order).Select(x => x.GetType()))));
}
