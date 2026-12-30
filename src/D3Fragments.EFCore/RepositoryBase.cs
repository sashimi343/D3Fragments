using System.Globalization;
using System.Linq.Expressions;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace D3Fragments.EFCore;

/// <summary>
///     <para xml:lang="en">Base class for EF Core implementations of <see cref="IRepository{TAggregate, TId}"/>. Methods only change the tracked state of <typeparamref name="TContext"/>; saving is done by the Unit of Work. The only exceptions are <see cref="ExecuteImmediateAsync{T}"/> and <see cref="AddRangeImmediateAsync"/>, which save pending changes without committing them.</para>
///     <para xml:lang="ja"><see cref="IRepository{TAggregate, TId}"/>のEF Core実装の基底クラス。各メソッドは<typeparamref name="TContext"/>の追跡状態を変更するのみで、保存はUnit of Workが行う。例外は<see cref="ExecuteImmediateAsync{T}"/>と<see cref="AddRangeImmediateAsync"/>のみで、未保存の変更をCommitせずに保存する。</para>
/// </summary>
/// <remarks>
///     <para xml:lang="en">Aggregates must be loaded with change tracking enabled. Changes to an aggregate loaded with <c>AsNoTracking()</c> are silently lost. To load child entities, override <see cref="AggregateQuery"/> (e.g. with <c>Include</c>) and use it in custom query methods as well.</para>
///     <para xml:lang="ja">集約は変更追跡を有効にしたまま取得すること。<c>AsNoTracking()</c>で取得した集約への変更は、エラーにならず失われる。子エンティティを読み込む場合は<see cref="AggregateQuery"/>をオーバーライドし（<c>Include</c>等）、独自の取得メソッドでも使うこと。</para>
/// </remarks>
/// <typeparam name="TContext">
///     <para xml:lang="en">The type of the <see cref="DbContext"/>.</para>
///     <para xml:lang="ja"><see cref="DbContext"/>の型。</para>
/// </typeparam>
/// <typeparam name="TAggregate">
///     <para xml:lang="en">The type of the aggregate root.</para>
///     <para xml:lang="ja">集約ルートの型。</para>
/// </typeparam>
/// <typeparam name="TId">
///     <para xml:lang="en">The type of the aggregate root's ID.</para>
///     <para xml:lang="ja">集約ルートのID型。</para>
/// </typeparam>
/// <param name="dbContext">
///     <para xml:lang="en">The <see cref="DbContext"/> shared with the Unit of Work in the same scope.</para>
///     <para xml:lang="ja">同じスコープのUnit of Workと共有する<see cref="DbContext"/>。</para>
/// </param>
public abstract class RepositoryBase<TContext, TAggregate, TId>(TContext dbContext) : IRepository<TAggregate, TId>
    where TContext : DbContext
    where TAggregate : AggregateRoot<TId>
    where TId : notnull
{
    /// <summary>
    ///     <para xml:lang="en">Gets the <see cref="DbContext"/>.</para>
    ///     <para xml:lang="ja"><see cref="DbContext"/>を取得する。</para>
    /// </summary>
    protected TContext DbContext { get; } = dbContext;

    /// <summary>
    ///     <para xml:lang="en">Gets the <see cref="DbSet{TEntity}"/> of the aggregate root.</para>
    ///     <para xml:lang="ja">集約ルートの<see cref="DbSet{TEntity}"/>を取得する。</para>
    /// </summary>
    protected DbSet<TAggregate> Set => DbContext.Set<TAggregate>();

    /// <summary>
    ///     <para xml:lang="en">Gets the query that loads the whole aggregate, including its child entities. <see cref="FindAsync"/> uses it, and custom query methods should start from it as well. The default is <see cref="Set"/>, which loads only the aggregate root.</para>
    ///     <para xml:lang="ja">子エンティティを含めて集約全体を読み込むクエリを取得する。<see cref="FindAsync"/>はこのクエリを使い、独自の取得メソッドもこのクエリから始めること。既定値は集約ルートだけを読み込む<see cref="Set"/>。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">Override it with <c>Include</c> when the aggregate has child entities. Do not use <c>AsNoTracking()</c>.</para>
    ///     <para xml:lang="ja">集約が子エンティティを持つ場合は、<c>Include</c>を使ってオーバーライドする。<c>AsNoTracking()</c>は使わないこと。</para>
    /// </remarks>
    protected virtual IQueryable<TAggregate> AggregateQuery => Set;

    /// <inheritdoc />
    /// <remarks>
    ///     <para xml:lang="en">Queries the database with <see cref="AggregateQuery"/> every time, even if the aggregate is already tracked. An aggregate that has been added but not yet saved is not found.</para>
    ///     <para xml:lang="ja">集約が追跡中であっても、毎回<see cref="AggregateQuery"/>でデータベースに問い合わせる。追加済みで未保存の集約は見つからない。</para>
    /// </remarks>
    public virtual Task<TAggregate?> FindAsync(TId id, CancellationToken cancellationToken) =>
        AggregateQuery.SingleOrDefaultAsync(x => x.Id.Equals(id), cancellationToken);

    /// <inheritdoc />
    public virtual void Add(TAggregate aggregate) => Set.Add(aggregate);

    /// <inheritdoc />
    public virtual void Delete(DeletionToken<TAggregate> token)
    {
        ArgumentNullException.ThrowIfNull(token);
        Set.Remove(token.Entity);
    }

    /// <inheritdoc />
    public virtual Task<int> CountAsync(CancellationToken cancellationToken) => Set.CountAsync(cancellationToken);

    /// <inheritdoc />
    public virtual Task<bool> ExistsAsync(TId id, CancellationToken cancellationToken) =>
        Set.AnyAsync(x => x.Id.Equals(id), cancellationToken);

    /// <summary>
    ///     <para xml:lang="en">Finds the aggregate that satisfies a condition, locks the row of its root until the transaction ends, and returns its latest state in the database.</para>
    ///     <para xml:lang="ja">条件に合う集約を検索し、集約ルートの行をトランザクションが終わるまでロックして、データベースの最新の状態で返す。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">If another transaction holds the lock, this method waits until that transaction ends. Only the row of the aggregate root is locked; child entities are loaded with <see cref="AggregateQuery"/> without locking their rows. Transactions are serialized only when all of them lock the same aggregate with this method.</para>
    ///     <para xml:lang="ja">別のトランザクションがロックしている場合は、そのトランザクションが終わるまで待つ。ロックするのは集約ルートの行だけで、子エンティティは行をロックせずに<see cref="AggregateQuery"/>で読み込む。処理が直列になるのは、すべてのトランザクションがこのメソッドで同じ集約をロックする場合に限る。</para>
    ///     <para xml:lang="en">Lock the aggregate before loading it. If <see cref="DbContext"/> already tracks the aggregate, this method throws an exception, because the values of tracked entities are not overwritten with the latest ones. If only a child entity has been loaded without its aggregate root, this is not detected, and the old values of the child entity remain. Pending changes of other aggregates are not saved.</para>
    ///     <para xml:lang="ja">集約は、取得する前にロックすること。追跡中のエンティティの値は最新の値で上書きされないため、<see cref="DbContext"/>がすでに集約を追跡している場合は例外をスローする。集約ルートを取得せずに子エンティティだけを取得していた場合は検出できず、子エンティティの古い値が残る。他の集約の未保存の変更は保存しない。</para>
    ///     <para xml:lang="en">PostgreSQL, SQL Server, and SQLite are supported. For other databases, override <see cref="AddRowLock"/>. The transaction must use an isolation level at which each query reads the latest committed data, such as READ COMMITTED.</para>
    ///     <para xml:lang="ja">PostgreSQL・SQL Server・SQLiteに対応する。それ以外のデータベースでは<see cref="AddRowLock"/>をオーバーライドすること。トランザクションの分離レベルは、READ COMMITTEDなど、クエリごとにCommit済みの最新のデータを読むものにすること。</para>
    /// </remarks>
    /// <param name="predicate">
    ///     <para xml:lang="en">The condition that identifies one aggregate.</para>
    ///     <para xml:lang="ja">1件の集約を特定する条件。</para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">A token to cancel the operation.</para>
    ///     <para xml:lang="ja">操作をキャンセルするためのトークン。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">The locked aggregate, or null if no aggregate satisfies the condition, including when it no longer satisfies the condition after waiting for the lock.</para>
    ///     <para xml:lang="ja">ロックした集約。条件に合う集約がない場合はnull（ロックを待つ間に条件に合わなくなった場合を含む）。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="predicate"/> is null.</para>
    ///     <para xml:lang="ja"><paramref name="predicate"/>がnullの場合にスローされる。</para>
    /// </exception>
    /// <exception cref="InvalidOperationException">
    ///     <para xml:lang="en">Thrown when no transaction has been started on <see cref="DbContext"/> (make the command implement <c>ITransactionalCommand</c>), when more than one aggregate satisfies the condition, or when <see cref="DbContext"/> already tracks the aggregate, including when it has been locked with this method.</para>
    ///     <para xml:lang="ja"><see cref="DbContext"/>でトランザクションが開始されていない場合（Commandに<c>ITransactionalCommand</c>を実装すること）、条件に合う集約が複数ある場合、または<see cref="DbContext"/>がすでに集約を追跡している場合（このメソッドでロック済みの場合を含む）にスローされる。</para>
    /// </exception>
    /// <exception cref="NotSupportedException">
    ///     <para xml:lang="en">Thrown when the default implementation of <see cref="AddRowLock"/> cannot add a row lock, such as when the database is not supported, or in SQL Server when the aggregate root is the base type of a TPC inheritance hierarchy mapped to multiple tables.</para>
    ///     <para xml:lang="ja">対応していないデータベースの場合や、SQL Serverで集約ルートが複数のテーブルに対応付けたTPC継承の基底型である場合など、<see cref="AddRowLock"/>の既定の実装で行ロックを付けられないときにスローされる。</para>
    /// </exception>
    protected async Task<TAggregate?> FindForUpdateAsync(Expression<Func<TAggregate, bool>> predicate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ThrowIfOutsideTransaction(ExceptionMessages.InvalidOperationException_LockOutsideTransaction);

        // 条件で直接ロックすると、条件がJOINになったときに参照先の行までロックするため、先にIDを確定する
        var target = await AggregateQuery.Where(predicate).Select(x => new { x.Id }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (target is null)
        {
            return null;
        }

        var id = target.Id;
        // 追跡中のエンティティはクエリの結果で上書きされず、ロックしても古い値のまま返るため、取得済みの集約は受け付けない
        if (DbContext.ChangeTracker.Entries<TAggregate>().Any(x => x.Entity.Id.Equals(id)))
        {
            throw new InvalidOperationException(string.Format(
                CultureInfo.CurrentCulture,
                ExceptionMessages.InvalidOperationException_LockTrackedAggregate,
                typeof(TAggregate).Name,
                id));
        }

        // ロックを待つ間に削除された行はロックできない。その後に同じIDで作り直された行を、ロックしないまま返すのを防ぐ
        if (!await TryLockRowAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // ロックを待つ間に、条件に合わなくなっている場合がある
        return await AggregateQuery.Where(x => x.Id.Equals(id)).SingleOrDefaultAsync(predicate, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    ///     <para xml:lang="en">Adds a row lock to a <c>SELECT</c> statement. <see cref="FindForUpdateAsync"/> uses it to lock the row of the aggregate root.</para>
    ///     <para xml:lang="ja"><c>SELECT</c>文に行ロックを付ける。<see cref="FindForUpdateAsync"/>が、集約ルートの行をロックするために使う。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">Override it to support other databases or to change the lock (e.g. <c>FOR NO KEY UPDATE</c> in PostgreSQL). The lock must be held until the transaction ends. The default implementation adds <c>FOR UPDATE</c> for PostgreSQL. For SQL Server, it adds <c>WITH (UPDLOCK, ROWLOCK)</c> and selects all columns, so that the row itself is locked instead of only an index key. For SQLite, it returns the statement unchanged, because SQLite has no row locks and allows only one write transaction at a time. Do not use a deferred transaction in SQLite, because it does not become a write transaction until the first write.</para>
    ///     <para xml:lang="ja">他のデータベースに対応する場合や、ロックの種類を変える場合（PostgreSQLの<c>FOR NO KEY UPDATE</c>など）にオーバーライドする。ロックは、トランザクションが終わるまで保持されるものにすること。既定の実装は、PostgreSQLでは<c>FOR UPDATE</c>を付ける。SQL Serverでは<c>WITH (UPDLOCK, ROWLOCK)</c>を付け、インデックスのキーだけでなく行の本体をロックするために、すべての列を取得する。SQLiteには行ロックがなく、書き込みトランザクションは同時に1つしか実行できないため、SQLをそのまま返す。SQLiteの遅延トランザクションは、最初の書き込みまで書き込みトランザクションにならないため使わないこと。</para>
    /// </remarks>
    /// <param name="selectSql">
    ///     <para xml:lang="en">The <c>SELECT</c> statement generated by EF Core that selects the ID of one aggregate root by its ID.</para>
    ///     <para xml:lang="ja">EF Coreが生成した、集約ルート1件のIDを、IDで検索する<c>SELECT</c>文。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">The statement with a row lock. It must return the locked row; if it returns no rows, <see cref="FindForUpdateAsync"/> returns null.</para>
    ///     <para xml:lang="ja">行ロックを付けたSQL。ロックした行を返すものにすること。1行も返さない場合、<see cref="FindForUpdateAsync"/>はnullを返す。</para>
    /// </returns>
    /// <exception cref="NotSupportedException">
    ///     <para xml:lang="en">Thrown when the default implementation cannot add a row lock to the statement for the database provider in use.</para>
    ///     <para xml:lang="ja">使用中のデータベースプロバイダーのSQLに、既定の実装では行ロックを付けられない場合にスローされる。</para>
    /// </exception>
    protected virtual string AddRowLock(string selectSql) => RowLockSql.Add(DbContext.Database.ProviderName, selectSql);

    /// <summary>
    ///     <para xml:lang="en">Executes an operation that runs against the database immediately, such as <c>ExecuteUpdateAsync</c>, <c>ExecuteDeleteAsync</c>, or <c>Database.ExecuteSqlAsync</c>. Pending tracked changes are saved before the operation, without committing the transaction.</para>
    ///     <para xml:lang="ja"><c>ExecuteUpdateAsync</c>・<c>ExecuteDeleteAsync</c>・<c>Database.ExecuteSqlAsync</c>など、データベースに即時に実行される操作を実行する。操作の前に、追跡中の未保存の変更を保存する（トランザクションはCommitしない）。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">The pending changes are saved in the same way as the Unit of Work saves them: <c>UpdatedAt</c> and <c>Version</c> are updated, and optimistic concurrency conflicts are converted to <see cref="ConcurrencyConflictOccurredException"/>. Before-commit domain event handlers are not called by this save; they are called when the Unit of Work saves at the end of the command. If the command fails, the saved changes are rolled back with the transaction, except when the command is an <see cref="D3Fragments.Application.ISaveChangesOnFailure"/> and the save after the handler throws a <see cref="DomainException"/> succeeds; in that case they are committed.</para>
    ///     <para xml:lang="ja">未保存の変更は、Unit of Workと同じく<c>UpdatedAt</c>・<c>Version</c>を更新して保存し、楽観ロックの競合は<see cref="ConcurrencyConflictOccurredException"/>に変換する。この保存ではCommit前のドメインイベントハンドラーは呼ばれず、Commandの終了時にUnit of Workが保存するときに呼ばれる。Commandが失敗した場合、保存した変更はトランザクションとともにロールバックされる。ただし<see cref="D3Fragments.Application.ISaveChangesOnFailure"/>のCommandで、Handlerが<see cref="DomainException"/>をスローした後の保存が成功した場合はCommitされる。</para>
    ///     <para xml:lang="en">The operation is not reflected in tracked entities. An <c>ExecuteUpdate</c> on an aggregate table does not update <c>UpdatedAt</c> or <c>Version</c>; set them in the operation if needed.</para>
    ///     <para xml:lang="ja">操作の結果は、追跡中のエンティティには反映されない。集約のテーブルに対する<c>ExecuteUpdate</c>では<c>UpdatedAt</c>・<c>Version</c>は更新されないため、必要であれば操作の中で設定すること。</para>
    /// </remarks>
    /// <typeparam name="T">
    ///     <para xml:lang="en">The type of the result of the operation.</para>
    ///     <para xml:lang="ja">操作の結果の型。</para>
    /// </typeparam>
    /// <param name="operation">
    ///     <para xml:lang="en">The operation to execute. It receives <paramref name="cancellationToken"/>.</para>
    ///     <para xml:lang="ja">実行する操作。<paramref name="cancellationToken"/>を受け取る。</para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">A token to cancel the operation.</para>
    ///     <para xml:lang="ja">操作をキャンセルするためのトークン。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">The result of <paramref name="operation"/>.</para>
    ///     <para xml:lang="ja"><paramref name="operation"/>の結果。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="operation"/> is null.</para>
    ///     <para xml:lang="ja"><paramref name="operation"/>がnullの場合にスローされる。</para>
    /// </exception>
    /// <exception cref="InvalidOperationException">
    ///     <para xml:lang="en">Thrown when no transaction has been started on <see cref="DbContext"/>. Make the command implement <c>ITransactionalCommand</c>.</para>
    ///     <para xml:lang="ja"><see cref="DbContext"/>でトランザクションが開始されていない場合にスローされる。Commandに<c>ITransactionalCommand</c>を実装すること。</para>
    /// </exception>
    /// <exception cref="ConcurrencyConflictOccurredException">
    ///     <para xml:lang="en">Thrown when saving the pending changes causes an optimistic concurrency conflict.</para>
    ///     <para xml:lang="ja">未保存の変更の保存で楽観ロックの競合が発生した場合にスローされる。</para>
    /// </exception>
    protected async Task<T> ExecuteImmediateAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ThrowIfOutsideTransaction(ExceptionMessages.InvalidOperationException_ImmediateOperationOutsideTransaction);

        await EfUnitOfWork<TContext>.SaveChangesConvertingConflictAsync(DbContext, cancellationToken).ConfigureAwait(false);
        return await operation(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    ///     <para xml:lang="en">Adds aggregates, saves them immediately without committing the transaction, and stops tracking them. Use it to add a large number of aggregates page by page in one command without accumulating tracked entities.</para>
    ///     <para xml:lang="ja">複数の集約を追加してその場で保存し（トランザクションはCommitしない）、変更追跡から外す。1つのCommandで大量の集約をページ単位で追加するときに、追跡中のエンティティを溜めないために使う。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">Child entities of the added aggregates are also saved and no longer tracked. If saving fails, the aggregates passed to this method are not tracked either. Other tracked entities remain tracked, and their pending changes are saved together in the same way as <see cref="ExecuteImmediateAsync{T}"/>. If the command fails, the saved changes are rolled back with the transaction, under the same conditions as <see cref="ExecuteImmediateAsync{T}"/>.</para>
    ///     <para xml:lang="ja">追加した集約の子エンティティも保存し、変更追跡から外す。保存に失敗した場合も、渡した集約は変更追跡に残らない。それ以外の追跡中のエンティティは追跡されたまま残り、未保存の変更は<see cref="ExecuteImmediateAsync{T}"/>と同じ方法で一緒に保存する。Commandが失敗した場合、保存した変更は<see cref="ExecuteImmediateAsync{T}"/>と同じ条件でトランザクションとともにロールバックされる。</para>
    ///     <para xml:lang="en">Changes made to the passed instances after this method completes are not saved. Aggregates that have domain events are rejected because the events would not be dispatched after tracking stops.</para>
    ///     <para xml:lang="ja">このメソッドの完了後に、渡したインスタンスに加えた変更は保存されない。変更追跡を外すとドメインイベントが配信されなくなるため、ドメインイベントを持つ集約は受け付けない。</para>
    /// </remarks>
    /// <param name="aggregates">
    ///     <para xml:lang="en">The aggregates to add. They must not be tracked yet and must not have domain events.</para>
    ///     <para xml:lang="ja">追加する集約。まだ追跡されておらず、ドメインイベントを持たないこと。</para>
    /// </param>
    /// <param name="cancellationToken">
    ///     <para xml:lang="en">A token to cancel the operation.</para>
    ///     <para xml:lang="ja">操作をキャンセルするためのトークン。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">A task that represents the asynchronous operation.</para>
    ///     <para xml:lang="ja">非同期操作を表すタスク。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="aggregates"/> is null or contains null.</para>
    ///     <para xml:lang="ja"><paramref name="aggregates"/>がnullの場合、またはnullを含む場合にスローされる。</para>
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <para xml:lang="en">Thrown when <paramref name="aggregates"/> contains an aggregate that is already tracked or has domain events. Nothing is added or saved in this case.</para>
    ///     <para xml:lang="ja"><paramref name="aggregates"/>に、すでに追跡されている集約またはドメインイベントを持つ集約が含まれる場合にスローされる。この場合、追加も保存も行わない。</para>
    /// </exception>
    /// <exception cref="InvalidOperationException">
    ///     <para xml:lang="en">Thrown when no transaction has been started on <see cref="DbContext"/>. Make the command implement <c>ITransactionalCommand</c>. Also thrown when different instances with the same ID are passed, or when another instance with the same ID is already tracked. In this case, do not catch the exception and continue, because subsequent operations on the same <see cref="DbContext"/> fail.</para>
    ///     <para xml:lang="ja"><see cref="DbContext"/>でトランザクションが開始されていない場合にスローされる。Commandに<c>ITransactionalCommand</c>を実装すること。同じIDの別のインスタンスを渡した場合や、同じIDの別のインスタンスがすでに追跡されている場合にもスローされる。この場合は、同じ<see cref="DbContext"/>での以降の操作が失敗するため、例外を捕捉して処理を続けないこと。</para>
    /// </exception>
    /// <exception cref="ConcurrencyConflictOccurredException">
    ///     <para xml:lang="en">Thrown when saving the pending changes causes an optimistic concurrency conflict.</para>
    ///     <para xml:lang="ja">未保存の変更の保存で楽観ロックの競合が発生した場合にスローされる。</para>
    /// </exception>
    protected async Task AddRangeImmediateAsync(IEnumerable<TAggregate> aggregates, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(aggregates);
        ThrowIfOutsideTransaction(ExceptionMessages.InvalidOperationException_ImmediateOperationOutsideTransaction);

        var targets = aggregates.ToList();
        foreach (var aggregate in targets)
        {
            if (DbContext.Entry(aggregate).State != EntityState.Detached)
            {
                throw new ArgumentException(ExceptionMessages.ArgumentException_ImmediateAddAlreadyTracked, nameof(aggregates));
            }

            if (((IHasDomainEvents)aggregate).DomainEvents.Count > 0)
            {
                throw new ArgumentException(ExceptionMessages.ArgumentException_ImmediateAddHasDomainEvents, nameof(aggregates));
            }
        }

        // 子エンティティも含めて、この追加で新しく追跡されたエントリだけを集める
        var addedEntries = new List<EntityEntry>();
        void OnTracked(object? sender, EntityTrackedEventArgs e) => addedEntries.Add(e.Entry);
        try
        {
            DbContext.ChangeTracker.Tracked += OnTracked;
            try
            {
                Set.AddRange(targets);
            }
            finally
            {
                DbContext.ChangeTracker.Tracked -= OnTracked;
            }

            await EfUnitOfWork<TContext>.SaveChangesConvertingConflictAsync(DbContext, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 失敗した場合も外す。追加待ちのまま残すと、呼び出し元が例外を捕捉して続けたときに、次の保存でも同じ失敗を繰り返すため。
            StopTracking(addedEntries);
        }
    }

    private async Task<bool> TryLockRowAsync(TId id, CancellationToken cancellationToken)
    {
        // クエリフィルターが他のテーブルを参照すると、JOINした行までロックするため外す。フィルターは、IDの確定と最後の取得で適用される
        var command = Set.IgnoreQueryFilters().Where(x => x.Id.Equals(id)).Select(x => new { x.Id }).CreateDbCommand();
        await using (command.ConfigureAwait(false))
        {
            var parameters = command.Parameters.Cast<object>().ToList();
            // 1つのパラメーターは複数のコマンドに属せないため、実行するコマンドへ移す
            command.Parameters.Clear();
            // IRawSqlCommandBuilder はSQLを書式文字列として扱うため、波括弧をエスケープする
            var sql = AddRowLock(command.CommandText).Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
            // ExecuteSqlRawAsync はSELECTの結果の有無を返さない。DbCommandを直接実行すると、EF Coreのログに残らずInterceptorも呼ばれない
            var rawSql = DbContext.GetService<IRawSqlCommandBuilder>().Build(sql, parameters, DbContext.Model);
            var firstColumn = await rawSql.RelationalCommand.ExecuteScalarAsync(
                new RelationalCommandParameterObject(
                    DbContext.GetService<IRelationalConnection>(),
                    rawSql.ParameterValues,
                    readerColumns: null,
                    DbContext,
                    DbContext.GetService<IRelationalCommandDiagnosticsLogger>(),
                    CommandSource.ExecuteSqlRaw),
                cancellationToken).ConfigureAwait(false);
            return firstColumn is not null;
        }
    }

    // ChangeTracker.Clear() は他の集約の追跡まで消すため、1件ずつ外す
    private void StopTracking(List<EntityEntry> entries)
    {
        // 既定では、外したエンティティを必須の外部キーで参照する他の集約まで連鎖して外れるため、外す間だけ連鎖を止める
        var changeTracker = DbContext.ChangeTracker;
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

    private void ThrowIfOutsideTransaction(string message)
    {
        // TransactionalTestBase はトランザクションを DbContext で直接開始するため、EfUnitOfWork ではなく DbContext で判定する
        if (DbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(message);
        }
    }
}

/// <summary>
///     <para xml:lang="en">Base class for EF Core repositories of aggregate roots whose ID is a <see cref="UuidV7"/>. A shortcut for <see cref="RepositoryBase{TContext, TAggregate, TId}"/>.</para>
///     <para xml:lang="ja">IDが<see cref="UuidV7"/>の集約ルート用EF Coreリポジトリの基底クラス。<see cref="RepositoryBase{TContext, TAggregate, TId}"/>のショートカット。</para>
/// </summary>
/// <typeparam name="TContext">
///     <para xml:lang="en">The type of the <see cref="DbContext"/>.</para>
///     <para xml:lang="ja"><see cref="DbContext"/>の型。</para>
/// </typeparam>
/// <typeparam name="TAggregate">
///     <para xml:lang="en">The type of the aggregate root.</para>
///     <para xml:lang="ja">集約ルートの型。</para>
/// </typeparam>
/// <param name="dbContext">
///     <para xml:lang="en">The <see cref="DbContext"/> shared with the Unit of Work in the same scope.</para>
///     <para xml:lang="ja">同じスコープのUnit of Workと共有する<see cref="DbContext"/>。</para>
/// </param>
public abstract class RepositoryBase<TContext, TAggregate>(TContext dbContext)
    : RepositoryBase<TContext, TAggregate, UuidV7>(dbContext), IRepository<TAggregate>
    where TContext : DbContext
    where TAggregate : AggregateRoot<UuidV7>
{
}
