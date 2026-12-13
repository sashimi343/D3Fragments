using D3Fragments.Application.Resources;

namespace D3Fragments.Application;

/// <summary>
///     <para xml:lang="en">Executes steps that have side effects outside the database (such as calling an external API) together with their compensations, within the execution of a request. When the request fails, <see cref="CompensationBehavior{TRequest, TResponse}"/> invokes the compensations of the completed steps in reverse order: on an exception from the handler, on a failure of the save, and on a failure of the commit. When the request succeeds, the compensations are discarded. The compensations are held only in memory; they are not invoked when a compensation itself fails or when the process terminates abnormally. Registered as a scoped service by <see cref="D3FragmentsApplicationServiceCollectionExtensions.AddD3FragmentsApplication"/>.</para>
///     <para xml:lang="ja">リクエストの実行の中で、データベースの外部に副作用を持つステップ（外部APIの呼び出しなど）を、その補償処理と組にして実行する。リクエストが失敗した場合（Handlerの例外、保存の失敗、Commitの失敗）、<see cref="CompensationBehavior{TRequest, TResponse}"/>が完了したステップの補償処理を登録の逆順に呼び出す。リクエストが成功した場合、補償処理は破棄される。補償処理はメモリ上だけに保持するため、補償処理自体が失敗した場合やプロセスが異常終了した場合は補償されない。<see cref="D3FragmentsApplicationServiceCollectionExtensions.AddD3FragmentsApplication"/>がScopedで登録する。</para>
/// </summary>
public sealed class CompensationScope
{
    // 補償処理の登録先は、CompensationBehaviorの実行ごとに非同期の流れに持つ。
    // 同じスコープで並行する実行や、入れ子の実行の登録が混ざらないようにするため
    private readonly AsyncLocal<Frame?> _current = new();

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
    /// <exception cref="InvalidOperationException">
    ///     <para xml:lang="en">Thrown when this method is called outside the execution of a request through <see cref="IRequestExecutor{TRequest, TResponse}"/>. The step is not executed.</para>
    ///     <para xml:lang="ja"><see cref="IRequestExecutor{TRequest, TResponse}"/>によるリクエストの実行の外で呼び出した場合にスローされる。ステップは実行されない。</para>
    /// </exception>
    public async Task<T> StepAsync<T>(
        Func<CancellationToken, Task<T>> step,
        Func<T, CancellationToken, Task> compensate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(compensate);

        // 補償できない呼び出しを防ぐため、ステップを実行する前に登録先を確かめる
        var frame = _current.Value ?? throw new InvalidOperationException(ExceptionMessages.InvalidOperationException_CompensationScopeOutsideRequest);

        // ステップが失敗した場合、外部には何も起きていないとみなし、補償処理を登録しない
        var result = await step(cancellationToken).ConfigureAwait(false);
        frame.Add(ct => compensate(result, ct));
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
    /// <exception cref="InvalidOperationException">
    ///     <para xml:lang="en">Thrown when this method is called outside the execution of a request through <see cref="IRequestExecutor{TRequest, TResponse}"/>. The step is not executed.</para>
    ///     <para xml:lang="ja"><see cref="IRequestExecutor{TRequest, TResponse}"/>によるリクエストの実行の外で呼び出した場合にスローされる。ステップは実行されない。</para>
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

    // 実行の登録先を新しく用意する。呼び出し元の非同期メソッドが終わると、AsyncLocalの値は自動的に元に戻る
    internal Frame Begin()
    {
        var frame = new Frame();
        _current.Value = frame;
        return frame;
    }

    // 1回の実行で登録された補償処理。Handlerが並行して実行したステップも同じ実行に登録されるため、lockで守る
    internal sealed class Frame
    {
        private readonly List<Func<CancellationToken, Task>> _compensations = [];

        public void Add(Func<CancellationToken, Task> compensation)
        {
            lock (_compensations)
            {
                _compensations.Add(compensation);
            }
        }

        // 登録順のコピーを返す
        public List<Func<CancellationToken, Task>> ToList()
        {
            lock (_compensations)
            {
                return [.. _compensations];
            }
        }
    }
}
