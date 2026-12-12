namespace D3Fragments;

/// <summary>
///     <para xml:lang="en">Provides extension methods for <see cref="IRepository{TAggregate, TId}"/>.</para>
///     <para xml:lang="ja"><see cref="IRepository{TAggregate, TId}"/>に対する拡張メソッドを提供する。</para>
/// </summary>
public static class RepositoryExtensions
{
    /// <summary>
    ///     <para xml:lang="en">Finds an aggregate by its ID, and throws <see cref="EntityNotFoundException"/> if no aggregate has the ID. The exception message contains the type name of the aggregate and the ID.</para>
    ///     <para xml:lang="ja">IDを指定して集約を取得する。指定したIDの集約が存在しない場合は<see cref="EntityNotFoundException"/>をスローする。例外のメッセージには集約の型名とIDが含まれる。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">Use <see cref="IRepository{TAggregate, TId}.FindAsync"/> when the absence of the aggregate is not an error. The aggregate is found regardless of who owns it; if aggregates of other users must also be reported as not found, check the owner and throw the exception yourself.</para>
    ///     <para xml:lang="ja">集約が存在しないことがエラーでない場合は<see cref="IRepository{TAggregate, TId}.FindAsync"/>を使う。集約は所有者に関係なく取得される。他のユーザーの集約も存在しないものとして扱う必要がある場合は、所有者を確認して自分で例外をスローすること。</para>
    /// </remarks>
    /// <typeparam name="TAggregate">
    ///     <para xml:lang="en">The type of the aggregate root.</para>
    ///     <para xml:lang="ja">集約ルートの型。</para>
    /// </typeparam>
    /// <typeparam name="TId">
    ///     <para xml:lang="en">The type of the aggregate root's ID.</para>
    ///     <para xml:lang="ja">集約ルートのID型。</para>
    /// </typeparam>
    /// <param name="repository">
    ///     <para xml:lang="en">The repository.</para>
    ///     <para xml:lang="ja">リポジトリ。</para>
    /// </param>
    /// <param name="id">
    ///     <para xml:lang="en">The ID of the aggregate.</para>
    ///     <para xml:lang="ja">集約のID。</para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">The cancellation token.</para>
    ///     <para xml:lang="ja">キャンセルトークン。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">The aggregate.</para>
    ///     <para xml:lang="ja">集約。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="repository"/> is null.</para>
    ///     <para xml:lang="ja"><paramref name="repository"/>がnullの場合にスローされる。</para>
    /// </exception>
    /// <exception cref="EntityNotFoundException">
    ///     <para xml:lang="en">Thrown when no aggregate has the specified ID.</para>
    ///     <para xml:lang="ja">指定したIDの集約が存在しない場合にスローされる。</para>
    /// </exception>
    public static async Task<TAggregate> FindOrThrowAsync<TAggregate, TId>(this IRepository<TAggregate, TId> repository, TId id, CancellationToken cancellationToken)
        where TAggregate : AggregateRoot<TId>
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(repository);
        return await repository.FindAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new EntityNotFoundException(typeof(TAggregate).Name, string.Format(ExceptionMessages.EntityNotFoundException_Id, id));
    }
}
