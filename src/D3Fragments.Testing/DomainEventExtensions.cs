namespace D3Fragments.Testing;

/// <summary>
///     <para xml:lang="en">Provides extension methods for domain events held by aggregates in tests.</para>
///     <para xml:lang="ja">テストで集約が保持するドメインイベントを扱う拡張メソッドを提供する。</para>
/// </summary>
public static class DomainEventExtensions
{
    /// <summary>
    ///     <para xml:lang="en">Returns the domain events held by the source and clears them.</para>
    ///     <para xml:lang="ja">保持しているドメインイベントを返し、それらを破棄する。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">Use this method to discard the events raised while arranging a test, so that only the events raised by the action under test remain. To verify the events, use <see cref="DomainEventAssert"/>.</para>
    ///     <para xml:lang="ja">テストの準備中に発行されたイベントを破棄し、テスト対象の操作で発行されたイベントだけを残すために使う。イベントの検証には<see cref="DomainEventAssert"/>を使う。</para>
    /// </remarks>
    /// <param name="source">
    ///     <para xml:lang="en">The aggregate that holds domain events.</para>
    ///     <para xml:lang="ja">ドメインイベントを保持する集約。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">The domain events that the source held, in the order they were raised.</para>
    ///     <para xml:lang="ja">保持していたドメインイベント（発行順）。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="source"/> is <see langword="null"/>.</para>
    ///     <para xml:lang="ja"><paramref name="source"/>が<see langword="null"/>の場合にスローされる。</para>
    /// </exception>
    public static IReadOnlyList<IDomainEvent> PopDomainEvents(this IHasDomainEvents source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var events = source.DomainEvents.ToArray();
        source.ClearDomainEvents();
        return events;
    }
}
