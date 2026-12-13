namespace D3Fragments.Application;

// ISaveChangesOnFailureのCommandで、UnitOfWorkBehaviorが変更を保存できたDomainExceptionを、リクエストの実行の間だけ記録する。
// TransactionBehaviorは記録された例外のときだけCommitし（保存そのものの失敗ではロールバックするため）、
// RetryOnConflictBehaviorは記録された例外をやり直さない（保存・Commit済みの変更を重複させないため）。
// 記録先は非同期の流れごとに持ち、Unit of Workのインスタンスで照合する。
// 別スコープで実行した内側のCommand（同じ値のCommandでも、Unit of Workは別のインスタンス）や、並行する実行の記録とは混ざらない。
internal static class SavedFailures
{
    private static readonly AsyncLocal<Scope?> Current = new();

    // 実行の間、Unit of Workの記録先を用意する。同じUnit of Workの記録先がすでにあれば、それを使う
    public static IDisposable Track(IUnitOfWork unitOfWork)
    {
        if (Current.Value is { } current && ReferenceEquals(current.UnitOfWork, unitOfWork))
        {
            return NoopDisposable.Instance;
        }

        var previous = Current.Value;
        Current.Value = new Scope(unitOfWork);
        return new Restorer(previous);
    }

    public static void Add(IUnitOfWork unitOfWork, Exception exception)
    {
        if (Current.Value is { } current && ReferenceEquals(current.UnitOfWork, unitOfWork))
        {
            current.Exceptions.Add(exception);
        }
    }

    public static bool Contains(IUnitOfWork unitOfWork, Exception exception) =>
        Current.Value is { } current && ReferenceEquals(current.UnitOfWork, unitOfWork) && current.Exceptions.Contains(exception);

    private sealed class Scope(IUnitOfWork unitOfWork)
    {
        public IUnitOfWork UnitOfWork { get; } = unitOfWork;

        // 例外の等価性は参照で判断する（同じUnit of Workで実行した別のCommandの記録が加わっても、互いの判定に影響しない）
        public HashSet<Exception> Exceptions { get; } = new(ReferenceEqualityComparer.Instance);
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
