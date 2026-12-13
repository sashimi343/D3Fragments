using Microsoft.Extensions.Logging;

namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">Provides options for the application layer features registered by <see cref="D3FragmentsApplicationServiceCollectionExtensions.AddD3FragmentsApplication"/>.</para>
///     <para xml:lang="ja"><see cref="D3FragmentsApplicationServiceCollectionExtensions.AddD3FragmentsApplication"/>で登録するアプリケーション層の機能のオプションを提供する。</para>
/// </summary>
public sealed class D3FragmentsApplicationOptions
{
    /// <summary>
    ///     <para xml:lang="en">Gets or sets the event ID of the error log written when an <see cref="IAfterCommitDomainEventHandler{TEvent}"/> throws an exception.</para>
    ///     <para xml:lang="ja"><see cref="IAfterCommitDomainEventHandler{TEvent}"/>が例外をスローした場合に出力するエラーログのイベントIDを取得または設定する。</para>
    /// </summary>
    /// <value>
    ///     <para xml:lang="en">The event ID. The default is <c>1001</c> (<c>AfterCommitHandlerFailed</c>).</para>
    ///     <para xml:lang="ja">イベントID。既定値は<c>1001</c>（<c>AfterCommitHandlerFailed</c>）。</para>
    /// </value>
    public EventId AfterCommitHandlerFailedEventId { get; set; } = new(1001, "AfterCommitHandlerFailed");

    /// <summary>
    ///     <para xml:lang="en">Gets or sets the event ID of the error log written when unsaved changes remain after the <see cref="IAfterCommitDomainEventHandler{TEvent}"/> instances have been invoked, which means that a handler modified entities directly. The changes are discarded.</para>
    ///     <para xml:lang="ja"><see cref="IAfterCommitDomainEventHandler{TEvent}"/>の呼び出し後に未保存の変更が残っていた（ハンドラーがエンティティを直接変更した）場合に出力するエラーログのイベントIDを取得または設定する。変更は破棄される。</para>
    /// </summary>
    /// <value>
    ///     <para xml:lang="en">The event ID. The default is <c>1002</c> (<c>AfterCommitChangesDiscarded</c>).</para>
    ///     <para xml:lang="ja">イベントID。既定値は<c>1002</c>（<c>AfterCommitChangesDiscarded</c>）。</para>
    /// </value>
    public EventId AfterCommitChangesDiscardedEventId { get; set; } = new(1002, "AfterCommitChangesDiscarded");

    /// <summary>
    ///     <para xml:lang="en">Gets or sets the maximum number of times that a command marked with <see cref="IRetryOnConflict"/> is executed again when saving its changes causes an optimistic concurrency conflict.</para>
    ///     <para xml:lang="ja"><see cref="IRetryOnConflict"/>を指定したCommandについて、変更の保存で楽観ロックの競合が発生した場合にやり直す最大回数を取得または設定する。</para>
    /// </summary>
    /// <value>
    ///     <para xml:lang="en">The maximum number of retries, not including the first execution. <c>0</c> disables the retry. The default is <c>3</c>.</para>
    ///     <para xml:lang="ja">最初の実行を含まない、やり直しの最大回数。<c>0</c>の場合はやり直さない。既定値は<c>3</c>。</para>
    /// </value>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <para xml:lang="en">Thrown when the value is negative.</para>
    ///     <para xml:lang="ja">負の値を設定した場合にスローされる。</para>
    /// </exception>
    public int MaxConflictRetryCount
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = 3;

    /// <summary>
    ///     <para xml:lang="en">Gets or sets the event ID of the warning log written when a command marked with <see cref="IRetryOnConflict"/> is executed again because of an optimistic concurrency conflict.</para>
    ///     <para xml:lang="ja"><see cref="IRetryOnConflict"/>を指定したCommandを、楽観ロックの競合によりやり直す場合に出力する警告ログのイベントIDを取得または設定する。</para>
    /// </summary>
    /// <value>
    ///     <para xml:lang="en">The event ID. The default is <c>1003</c> (<c>ConflictRetried</c>).</para>
    ///     <para xml:lang="ja">イベントID。既定値は<c>1003</c>（<c>ConflictRetried</c>）。</para>
    /// </value>
    public EventId ConflictRetriedEventId { get; set; } = new(1003, "ConflictRetried");

    /// <summary>
    ///     <para xml:lang="en">Gets or sets the event ID of the error log written when a compensation registered through <see cref="CompensationScope"/> throws an exception.</para>
    ///     <para xml:lang="ja"><see cref="CompensationScope"/>で登録した補償処理が例外をスローした場合に出力するエラーログのイベントIDを取得または設定する。</para>
    /// </summary>
    /// <value>
    ///     <para xml:lang="en">The event ID. The default is <c>1004</c> (<c>CompensationFailed</c>).</para>
    ///     <para xml:lang="ja">イベントID。既定値は<c>1004</c>（<c>CompensationFailed</c>）。</para>
    /// </value>
    public EventId CompensationFailedEventId { get; set; } = new(1004, "CompensationFailed");
}
