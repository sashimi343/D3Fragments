namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">Executes steps that have side effects outside the database (such as calling an external API) together with their compensations, within the execution of a request. When the request fails, <see cref="CompensationBehavior{TRequest, TResponse}"/> invokes the compensations of the completed steps in reverse order: on an exception from the handler, on a failure of the save, and on a failure of the commit. When the request succeeds, the compensations are discarded. The compensations are held only in memory; they are not invoked when a compensation itself fails or when the process terminates abnormally. Registered as a scoped service by <see cref="D3FragmentsApplicationServiceCollectionExtensions.AddD3FragmentsApplication"/>.</para>
///     <para xml:lang="ja">リクエストの実行の中で、データベースの外部に副作用を持つステップ（外部APIの呼び出しなど）を、その補償処理と組にして実行する。リクエストが失敗した場合（Handlerの例外、保存の失敗、Commitの失敗）、<see cref="CompensationBehavior{TRequest, TResponse}"/>が完了したステップの補償処理を登録の逆順に呼び出す。リクエストが成功した場合、補償処理は破棄される。補償処理はメモリ上だけに保持するため、補償処理自体が失敗した場合やプロセスが異常終了した場合は補償されない。<see cref="D3FragmentsApplicationServiceCollectionExtensions.AddD3FragmentsApplication"/>がScopedで登録する。</para>
/// </summary>
public sealed class CompensationScope
{
    private readonly List<Func<CancellationToken, Task>> _compensations = [];

    /// <summary>
    ///     <para xml:lang="en">Executes a step and, when the step completes, registers its compensation.</para>
    ///     <para xml:lang="ja">ステップを実行し、完了した場合にその補償処理を登録する。</para>
    /// </summary>
    /// <typeparam name="T">
    ///     <para xml:lang="en">The type of the result of the step.</para>
    ///     <para xml:lang="ja">ステップの結果の型。</para>
    /// </typeparam>
    /// <param name="step">
    ///     <para xml:lang="en">The step to execute.</para>
    ///     <para xml:lang="ja">実行するステップ。</para>
    /// </param>
    /// <param name="compensate">
    ///     <para xml:lang="en">The compensation that undoes the step. It receives the result of the step, and is invoked with <see cref="CancellationToken.None"/>.</para>
    ///     <para xml:lang="ja">ステップを取り消す補償処理。ステップの結果を受け取り、<see cref="CancellationToken.None"/>で呼び出される。</para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">The cancellation token passed to <paramref name="step"/>.</para>
    ///     <para xml:lang="ja"><paramref name="step"/>に渡すキャンセルトークン。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">The result of the step.</para>
    ///     <para xml:lang="ja">ステップの結果。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="step"/> or <paramref name="compensate"/> is <see langword="null"/>.</para>
    ///     <para xml:lang="ja"><paramref name="step"/>または<paramref name="compensate"/>が<see langword="null"/>の場合にスローされる。</para>
    /// </exception>
    public async Task<T> StepAsync<T>(
        Func<CancellationToken, Task<T>> step,
        Func<T, CancellationToken, Task> compensate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(compensate);

        // ステップが失敗した場合、外部には何も起きていないとみなし、補償処理を登録しない
        var result = await step(cancellationToken).ConfigureAwait(false);
        lock (_compensations)
        {
            _compensations.Add(ct => compensate(result, ct));
        }

        return result;
    }

    /// <summary>
    ///     <para xml:lang="en">Executes a step that returns no result and, when the step completes, registers its compensation.</para>
    ///     <para xml:lang="ja">結果を返さないステップを実行し、完了した場合にその補償処理を登録する。</para>
    /// </summary>
    /// <param name="step">
    ///     <para xml:lang="en">The step to execute.</para>
    ///     <para xml:lang="ja">実行するステップ。</para>
    /// </param>
    /// <param name="compensate">
    ///     <para xml:lang="en">The compensation that undoes the step. It is invoked with <see cref="CancellationToken.None"/>.</para>
    ///     <para xml:lang="ja">ステップを取り消す補償処理。<see cref="CancellationToken.None"/>で呼び出される。</para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">The cancellation token passed to <paramref name="step"/>.</para>
    ///     <para xml:lang="ja"><paramref name="step"/>に渡すキャンセルトークン。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">A task that represents the asynchronous operation.</para>
    ///     <para xml:lang="ja">非同期操作を表すタスク。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="step"/> or <paramref name="compensate"/> is <see langword="null"/>.</para>
    ///     <para xml:lang="ja"><paramref name="step"/>または<paramref name="compensate"/>が<see langword="null"/>の場合にスローされる。</para>
    /// </exception>
    public Task StepAsync(
        Func<CancellationToken, Task> step,
        Func<CancellationToken, Task> compensate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(compensate);
        return StepAsync(
            async ct =>
            {
                await step(ct).ConfigureAwait(false);
                return Unit.Value;
            },
            (_, ct) => compensate(ct),
            cancellationToken);
    }

    internal int Count
    {
        get
        {
            lock (_compensations)
            {
                return _compensations.Count;
            }
        }
    }

    // start以降に登録された補償処理を取り除き、登録順に返す。入れ子の実行では、内側の実行が登録した分だけを扱うため
    internal List<Func<CancellationToken, Task>> TakeFrom(int start)
    {
        lock (_compensations)
        {
            var taken = _compensations[start..];
            _compensations.RemoveRange(start, taken.Count);
            return taken;
        }
    }
}
