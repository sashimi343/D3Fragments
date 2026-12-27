using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace D3Fragments.EFCore;

// 追跡中のエンティティが属する集約を調べ、保存時に、変更された集約のUpdatedAt・Versionを更新する。
// 更新はD3DbContextとD3SaveChangesInterceptorが、集約のエントリの取得はRepositoryBaseが使う
internal static class AggregateUpdateTracker
{
    public static void MarkModifiedEntitiesAsUpdated(DbContext context)
    {
        // Entries() は変更検出を行うため、プロパティ変更・子エンティティの追加削除がこの時点で状態に反映される
        var entries = context.ChangeTracker.Entries().ToList();
        var principals = new PrincipalIndex(entries);
        var updated = new HashSet<IUpdateTrackable>(ReferenceEqualityComparer.Instance);
        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Modified && entry.Entity is IUpdateTrackable trackable)
            {
                updated.Add(trackable);
            }

            // 子エンティティの変更は、集約単位で競合を検知するため集約ルートの更新として扱う
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted) || IsAggregateRoot(entry.Entity.GetType()))
            {
                continue;
            }

            // 別の集約へ移された子（外部キーが変わった子）は、移動元と移動先の両方の集約の変更として扱う
            EntityEntry?[] parents = entry.State == EntityState.Modified
                ? [FindParent(entry, principals), FindParent(entry, principals, useOriginalValues: true)]
                : [FindParent(entry, principals)];
            foreach (var parent in parents)
            {
                if (FindAggregateRoot(parent, principals) is { State: EntityState.Unchanged or EntityState.Modified, Entity: IUpdateTrackable root })
                {
                    updated.Add(root);
                }
            }
        }

        // 集約ルート自身と子エンティティの両方が変更されていても、更新は1回だけ行う
        foreach (var trackable in updated)
        {
            trackable.MarkUpdated();
        }
    }

    // 集約ルートと、追跡中の子エンティティのエントリを返す。集約ルートは最後に返す。
    // 集約から外された子や、別の集約へ移された子も、変更前の親で判定して含める
    public static List<EntityEntry> FindAggregateEntries(EntityEntry root)
    {
        // Entries() は変更検出を行うため、未保存の変更がこの時点で状態に反映される
        var entries = root.Context.ChangeTracker.Entries().ToList();
        var principals = new PrincipalIndex(entries);
        bool BelongsToRoot(EntityEntry? parent) => ReferenceEquals(FindAggregateRoot(parent, principals)?.Entity, root.Entity);
        return
        [
            .. entries.Where(x => !IsAggregateRoot(x.Entity.GetType())
                && (BelongsToRoot(FindParent(x, principals))
                    || (x.State == EntityState.Modified && BelongsToRoot(FindParent(x, principals, useOriginalValues: true))))),
            root,
        ];
    }

    // parent から親をたどり、最初に見つかった集約ルートを返す
    private static EntityEntry? FindAggregateRoot(EntityEntry? parent, PrincipalIndex principals)
    {
        var visited = new HashSet<EntityEntry>();
        for (var current = parent; current is not null && visited.Add(current); current = FindParent(current, principals))
        {
            if (IsAggregateRoot(current.Entity.GetType()))
            {
                return current;
            }
        }
        return null;
    }

    // 親側に子へのナビゲーションがある外部キー（または所有関係）を集約の構成とみなし、親のエントリを探す。
    // 他の集約をIDのみで参照する外部キー（親側にナビゲーションがない）はたどらない
    // useOriginalValues が true の場合は、変更前の外部キーの値で親を探す（別の集約へ移される前の親）
    private static EntityEntry? FindParent(EntityEntry entry, PrincipalIndex principals, bool useOriginalValues = false)
    {
        foreach (var foreignKey in entry.Metadata.GetForeignKeys().Where(x => x.IsOwnership || x.PrincipalToDependent is not null))
        {
            // 削除された子や、コレクションから外されて外部キーがnullになった子は、変更前の値で親を特定する
            var keyValues = foreignKey.Properties.Select(p => useOriginalValues || entry.State == EntityState.Deleted ? entry.OriginalValues[p] : entry.CurrentValues[p] ?? entry.OriginalValues[p]).ToArray();
            if (keyValues.Any(x => x is null))
            {
                continue;
            }

            var parent = principals.Find(foreignKey, keyValues);
            if (parent is not null)
            {
                return parent;
            }
        }
        return null;
    }

    private static bool IsAggregateRoot(Type type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(AggregateRoot<>))
            {
                return true;
            }
        }
        return false;
    }

    // 追跡中のエントリを、親になるエンティティ型とキーの組ごとに、キーの値で引けるようにする。
    // 子の件数だけ全エントリを探索すると保存時間が件数の2乗で増えるため、必要になった組の索引を1回だけ作って使い回す
    private sealed class PrincipalIndex(List<EntityEntry> entries)
    {
        private static readonly IEqualityComparer<object?[]> KeyValuesComparer = EqualityComparer<object?[]>.Create(
            (x, y) => x!.SequenceEqual(y!),
            x => x.Aggregate(0, HashCode.Combine));

        private readonly Dictionary<(IEntityType, IKey), Dictionary<object?[], EntityEntry>> _indexes = [];

        public EntityEntry? Find(IForeignKey foreignKey, object?[] keyValues)
        {
            var indexKey = (foreignKey.PrincipalEntityType, foreignKey.PrincipalKey);
            if (!_indexes.TryGetValue(indexKey, out var index))
            {
                index = new(KeyValuesComparer);
                foreach (var candidate in entries.Where(x => foreignKey.PrincipalEntityType.IsAssignableFrom(x.Metadata)))
                {
                    index.TryAdd([.. foreignKey.PrincipalKey.Properties.Select(p => candidate.CurrentValues[p])], candidate);
                }
                _indexes.Add(indexKey, index);
            }
            return index.GetValueOrDefault(keyValues);
        }
    }
}
