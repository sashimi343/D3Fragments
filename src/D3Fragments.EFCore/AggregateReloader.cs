using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace D3Fragments.EFCore;

// 追跡中の集約を、インスタンスを変えずにデータベースの最新の値へ更新する
internal static class AggregateReloader
{
    private static readonly MethodInfo FindLatestMethod = typeof(AggregateReloader).GetMethod(nameof(FindLatestAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    // 読み直せないマッピングを含む場合に例外をスローする。古い値が残ったまま、エラーにならずに処理が続くのを防ぐ
    public static void EnsureReloadable(EntityEntry root, IEnumerable<EntityEntry> entries)
    {
        var unsupported = entries.FirstOrDefault(x => !IsReloadable(x));
        if (unsupported is not null)
        {
            throw new NotSupportedException(string.Format(
                CultureInfo.CurrentCulture,
                ExceptionMessages.NotSupportedException_TrackedAggregateNotReloadable,
                root.Metadata.ClrType.Name,
                unsupported.Metadata.DisplayName()));
        }
    }

    public static async Task ReloadAsync(IEnumerable<EntityEntry> entries, CancellationToken cancellationToken)
    {
        foreach (var entry in entries)
        {
            // 行が削除されていた親を読み直すと、その子も連鎖して追跡から外れる
            if (entry.State == EntityState.Detached)
            {
                continue;
            }

            if (!HasComplexCollection(entry.Metadata) || !await TryReattachWithLatestValuesAsync(entry, cancellationToken).ConfigureAwait(false))
            {
                await entry.ReloadAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // ChangeTracker.Clear() は他の集約の追跡まで消すため、1件ずつ外す
    public static void StopTracking(DbContext context, IEnumerable<EntityEntry> entries)
    {
        // 既定では、外したエンティティを必須の外部キーで参照する他の集約まで連鎖して外れるため、外す間だけ連鎖を止める
        var changeTracker = context.ChangeTracker;
        var cascadeDeleteTiming = changeTracker.CascadeDeleteTiming;
        changeTracker.CascadeDeleteTiming = CascadeTiming.Never;
        try
        {
            foreach (var entry in entries)
            {
                entry.State = EntityState.Detached;
            }
        }
        finally
        {
            changeTracker.CascadeDeleteTiming = cascadeDeleteTiming;
        }
    }

    private static bool IsReloadable(EntityEntry entry)
    {
        var entityType = entry.Metadata;
        // JSON列の所有コレクションの要素は、EF Coreが1件ずつ読み直すクエリに変換できない
        var isJsonCollectionElement = entityType.IsMappedToJson() && entityType.FindOwnership() is { IsUnique: false };
        // 多対多の関連は、別のトランザクションで外された要素がコレクションに残る
        var hasLoadedSkipNavigation = entityType.GetSkipNavigations().Any(x => entry.Collection(x.Name).IsLoaded);
        return !isJsonCollectionElement && !hasLoadedSkipNavigation;
    }

    private static bool HasComplexCollection(ITypeBase type) =>
        type.GetComplexProperties().Any(x => x.IsCollection || HasComplexCollection(x.ComplexType));

    // EF CoreのReloadAsyncは、Complex Collection（ComplexValueObjectCollection）を読み直せず、例外になるかnullにする。
    // 追跡中のまま値を設定すると、その後の変更が検出されないことがあるため、一度外して値を設定し、同じインスタンスを追跡し直す。
    // 行が削除されていた場合はfalseを返す
    private static async Task<bool> TryReattachWithLatestValuesAsync(EntityEntry entry, CancellationToken cancellationToken)
    {
        var databaseValues = await entry.GetDatabaseValuesAsync(cancellationToken).ConfigureAwait(false);
        var latest = await ((Task<object?>)FindLatestMethod.MakeGenericMethod(entry.Metadata.ClrType).Invoke(null, [entry, cancellationToken])!).ConfigureAwait(false);
        if (databaseValues is null || latest is null)
        {
            return false;
        }

        var context = entry.Context;
        var entity = entry.Entity;
        StopTracking(context, [entry]);
        var reattached = context.Entry(entity);
        reattached.CurrentValues.SetValues(latest);
        // シャドウプロパティ（外部キーなど）は、エンティティのインスタンスからは取得できない
        foreach (var property in reattached.Properties.Where(x => x.Metadata.IsShadowProperty()))
        {
            property.CurrentValue = databaseValues[property.Metadata];
        }

        reattached.State = EntityState.Unchanged;
        return true;
    }

    private static async Task<object?> FindLatestAsync<TEntity>(EntityEntry entry, CancellationToken cancellationToken)
        where TEntity : class
    {
        var parameter = Expression.Parameter(typeof(TEntity));
        var keyEquals = entry.Metadata.FindPrimaryKey()!.Properties
            .Select(x => (Expression)Expression.Call(
                typeof(object),
                nameof(Equals),
                null,
                Expression.Convert(Expression.Call(typeof(EF), nameof(EF.Property), [x.ClrType], parameter, Expression.Constant(x.Name)), typeof(object)),
                Expression.Constant(entry.CurrentValues[x], typeof(object))))
            .Aggregate(Expression.AndAlso);
        return await entry.Context.Set<TEntity>()
            .IgnoreQueryFilters()
            .IgnoreAutoIncludes()
            .AsNoTracking()
            .SingleOrDefaultAsync(Expression.Lambda<Func<TEntity, bool>>(keyEquals, parameter), cancellationToken)
            .ConfigureAwait(false);
    }
}
