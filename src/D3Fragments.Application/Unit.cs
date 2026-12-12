namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">Represents the absence of a response. Used as the response type of <see cref="ICommand"/>.</para>
///     <para xml:lang="ja">応答が無いことを表す構造体。<see cref="ICommand"/>の応答の型として使用する。</para>
/// </summary>
public readonly record struct Unit
{
    /// <summary>
    ///     <para xml:lang="en">Gets the only value of <see cref="Unit"/>.</para>
    ///     <para xml:lang="ja"><see cref="Unit"/>の唯一の値を取得する。</para>
    /// </summary>
    public static readonly Unit Value;
}
