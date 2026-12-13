namespace D3Fragments.Application;

// ISaveChangesOnFailureのCommandで、UnitOfWorkBehaviorが変更を保存できたDomainExceptionを、リクエストの実行の間だけ記録する。
// TransactionBehaviorは記録された例外のときだけCommitし（保存そのものの失敗ではロールバックするため）、
// RetryOnConflictBehaviorは記録された例外をやり直さない（保存・Commit済みの変更を重複させないため）。
// 記録先は非同期の流れごとに持ち、リクエストで照合するため、別スコープで実行した内側のCommandや並行する実行の記録とは混ざらない。
internal static class SavedFailures
{
    private static readonly AsyncLocal<Scope?> Current = new();

    // 実行の間、リクエストの記録先を用意する。同じリクエストの記録先がすでにあれば、それを使う
    public static IDisposable Track(object request)
    {
        if (Current.Value is { } current && IsSameRequest(current.Request, request))
        {
            return NoopDisposable.Instance;
        }

        var previous = Current.Value;
        Current.Value = new Scope(request);
        return new Restorer(previous);
    }

    public static void Add(object request, Exception exception)
    {
        if (Current.Value is { } current && IsSameRequest(current.Request, request))
        {
            current.Exception = exception;
        }
    }

    public static bool Contains(object request, Exception exception) =>
        Current.Value is { } current && IsSameRequest(current.Request, request) && ReferenceEquals(current.Exception, exception);

    // 値型のリクエストはBehaviorごとに別のインスタンスにボックス化されるため、値で比べる
    private static bool IsSameRequest(object tracked, object request) =>
        ReferenceEquals(tracked, request) || (request.GetType().IsValueType && request.Equals(tracked));

    private sealed class Scope(object request)
    {
        public object Request { get; } = request;

        public Exception? Exception { get; set; }
    }

    private sealed class Restorer(Scope? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();

        public void Dispose()
        {
        }
    }
}
