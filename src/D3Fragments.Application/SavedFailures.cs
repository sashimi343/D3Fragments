using System.Runtime.CompilerServices;

namespace D3Fragments.Application;

// ISaveChangesOnFailureのCommandで、UnitOfWorkBehaviorが変更を保存できたDomainExceptionを記録する。
// TransactionBehaviorは、記録された例外のときだけCommitする（保存そのものの失敗ではロールバックするため）
internal static class SavedFailures
{
    private static readonly object Marker = new();

    // 例外のインスタンスに弱参照で関連付けるため、例外が回収されれば記録も消える
    private static readonly ConditionalWeakTable<Exception, object> Exceptions = new();

    public static void Add(Exception exception) => Exceptions.AddOrUpdate(exception, Marker);

    // 記録を取り除き、記録されていたかどうかを返す
    public static bool Remove(Exception exception) => Exceptions.Remove(exception);
}
