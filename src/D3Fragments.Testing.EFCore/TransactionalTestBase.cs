using System.Linq.Expressions;

using D3Fragments.Application;
using D3Fragments.EFCore;
using D3Fragments.EFCore.DomainEvents;
using D3Fragments.Testing.EFCore.Resources;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

using Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace D3Fragments.Testing.EFCore;

/// <summary>
///     <para xml:lang="en">Represents a base class for tests that run each test method in a database transaction and roll it back when the test finishes.</para>
///     <para xml:lang="ja">テストメソッドごとにデータベーストランザクションを開始し、テスト終了時にロールバックするテストの基底クラス。</para>
/// </summary>
/// <remarks>
///     <para xml:lang="en">Create repositories with <see cref="DbContext"/> so that the handler under test and the assertions share the same transaction. Data written in the transaction is not visible to other DbContext instances.</para>
///     <para xml:lang="ja">リポジトリは<see cref="DbContext"/>を渡して生成し、テスト対象のHandlerと検証が同じトランザクションを共有するようにする。トランザクション内のデータは他のDbContextインスタンスからは参照できない。</para>
/// </remarks>
/// <typeparam name="TDbContext">
///     <para xml:lang="en">The type of the DbContext.</para>
///     <para xml:lang="ja">DbContextの型。</para>
/// </typeparam>
/// <typeparam name="TFixture">
///     <para xml:lang="en">The type of the fixture that provides the database.</para>
///     <para xml:lang="ja">データベースを提供するフィクスチャの型。</para>
/// </typeparam>
public abstract class TransactionalTestBase<TDbContext, TFixture> : IAsyncLifetime
    where TDbContext : DbContext
    where TFixture : DatabaseContainerFixture<TDbContext>
{
    private readonly SpyDomainEventDispatcher _dispatcher = new();
    private IDbContextTransaction? _transaction;

    /// <summary>
    ///     <para xml:lang="en">Initializes a new instance of the <see cref="TransactionalTestBase{TDbContext, TFixture}"/> class.</para>
    ///     <para xml:lang="ja"><see cref="TransactionalTestBase{TDbContext, TFixture}"/>クラスの新しいインスタンスを初期化する。</para>
    /// </summary>
    /// <param name="fixture">
    ///     <para xml:lang="en">The fixture that provides the database.</para>
    ///     <para xml:lang="ja">データベースを提供するフィクスチャ。</para>
    /// </param>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="fixture"/> is <see langword="null"/>.</para>
    ///     <para xml:lang="ja"><paramref name="fixture"/>が<see langword="null"/>の場合にスローされる。</para>
    /// </exception>
    protected TransactionalTestBase(TFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        Fixture = fixture;
        DbContext = fixture.CreateDbContext();
        UnitOfWork = new SavepointUnitOfWork(DbContext, _dispatcher);
    }

    /// <summary>
    ///     <para xml:lang="en">Gets the fixture that provides the database.</para>
    ///     <para xml:lang="ja">データベースを提供するフィクスチャを取得する。</para>
    /// </summary>
    protected TFixture Fixture { get; }

    /// <summary>
    ///     <para xml:lang="en">Gets the DbContext used in the test. It is disposed when the test finishes.</para>
    ///     <para xml:lang="ja">テストで使用するDbContextを取得する。テスト終了時に破棄される。</para>
    /// </summary>
    protected TDbContext DbContext { get; }

    /// <summary>
    ///     <para xml:lang="en">Gets the Unit of Work that saves changes of <see cref="DbContext"/> and records dispatched domain events in <see cref="DispatchedEvents"/>.</para>
    ///     <para xml:lang="ja"><see cref="DbContext"/>の変更を保存し、発火したドメインイベントを<see cref="DispatchedEvents"/>に記録するUnit of Workを取得する。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en"><see cref="IUnitOfWork.ExecuteInTransactionAsync{TResponse}(Func{CancellationToken, Task{TResponse}}, CancellationToken)"/> runs the action within a savepoint of the test transaction, and rolls back to the savepoint when the action fails. Domain events saved in the action are recorded in <see cref="DispatchedEvents"/> after the action succeeds. As in production, a nested call throws <see cref="InvalidOperationException"/>.</para>
    ///     <para xml:lang="ja"><see cref="IUnitOfWork.ExecuteInTransactionAsync{TResponse}(Func{CancellationToken, Task{TResponse}}, CancellationToken)"/>は、テストのトランザクションのセーブポイントの中で処理を実行し、処理が失敗した場合はセーブポイントまでロールバックする。処理の中で保存したドメインイベントは、処理が成功した後に<see cref="DispatchedEvents"/>に記録される。本番と同じく、入れ子で呼び出すと<see cref="InvalidOperationException"/>がスローされる。</para>
    /// </remarks>
    protected IUnitOfWork UnitOfWork { get; }

    /// <summary>
    ///     <para xml:lang="en">Gets the <see cref="CompensationScope"/> used by the requests executed through <c>ExecuteAsync</c> and <c>TryExecuteAsync</c>. Pass it to the handler under test, so that a test can verify that the compensations of the handler are invoked when the request fails.</para>
    ///     <para xml:lang="ja"><c>ExecuteAsync</c>・<c>TryExecuteAsync</c>で実行するリクエストが使う<see cref="CompensationScope"/>を取得する。テスト対象のHandlerに渡すことで、リクエストが失敗した場合にHandlerの補償処理が呼び出されることを検証できる。</para>
    /// </summary>
    protected CompensationScope Compensation { get; } = new();

    /// <summary>
    ///     <para xml:lang="en">Gets the domain events that <see cref="UnitOfWork"/> saved and dispatched to the after-commit handlers, in dispatch order. Domain event handlers are not invoked.</para>
    ///     <para xml:lang="ja"><see cref="UnitOfWork"/>が保存し、Commit後のハンドラーへディスパッチしたドメインイベントを、ディスパッチ順に取得する。ドメインイベントハンドラーは呼び出さない。</para>
    /// </summary>
    protected IReadOnlyList<IDomainEvent> DispatchedEvents => _dispatcher.AfterCommitEvents;

    /// <inheritdoc/>
    public virtual async ValueTask InitializeAsync()
    {
        _transaction = await DbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public virtual async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            await _transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;
        }

        await DbContext.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    ///     <para xml:lang="en">Saves the entities as existing data. Domain events held by the entities are cleared without being dispatched.</para>
    ///     <para xml:lang="ja">エンティティを既存データとして保存する。エンティティが保持するドメインイベントは発火せずに破棄する。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">Entities of different types can be passed together. Related entities reachable through navigations are also saved. The change tracker is cleared after saving, so later queries read from the database.</para>
    ///     <para xml:lang="ja">型の異なるエンティティをまとめて渡せる。ナビゲーションで到達できる関連エンティティも保存される。保存後にChangeTrackerをクリアするため、以降のクエリはデータベースから読み込まれる。</para>
    /// </remarks>
    /// <param name="entities">
    ///     <para xml:lang="en">The entities to save.</para>
    ///     <para xml:lang="ja">保存するエンティティ。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">A task that represents the asynchronous operation.</para>
    ///     <para xml:lang="ja">非同期操作を表すタスク。</para>
    /// </returns>
    protected async Task SeedAsync(params IEnumerable<object> entities)
    {
        var list = entities.ToList();
        DbContext.AddRange(list);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);

        foreach (var source in list.OfType<IHasDomainEvents>())
        {
            source.ClearDomainEvents();
        }

        DbContext.ChangeTracker.Clear();
    }

    /// <summary>
    ///     <para xml:lang="en">Executes the handler through the pipeline behaviors of D3Fragments, and clears the change tracker.</para>
    ///     <para xml:lang="ja">D3FragmentsのPipeline Behaviorを通してHandlerを実行し、ChangeTrackerをクリアする。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">This method applies <see cref="RetryOnConflictBehavior{TRequest, TResponse}"/>, <see cref="CompensationBehavior{TRequest, TResponse}"/>, <see cref="TransactionBehavior{TRequest, TResponse}"/> and <see cref="UnitOfWorkBehavior{TRequest, TResponse}"/> with <see cref="UnitOfWork"/>, <see cref="Compensation"/> and the default <see cref="D3FragmentsApplicationOptions"/>. Pipeline behaviors defined by the application are not applied. Changes of a command are saved when the handler succeeds, and discarded when the handler throws an exception (except a <see cref="DomainException"/> of an <see cref="ISaveChangesOnFailure"/>). For an <see cref="ITransactionalCommand"/>, the database is also rolled back to the state before the execution. An <see cref="IRetryOnConflict"/> is executed again on a concurrency conflict. When the request fails, the compensations registered through <see cref="Compensation"/> are invoked. Domain events are dispatched when saving, and they can be verified with <see cref="DispatchedEvents"/>.</para>
    ///     <para xml:lang="ja">このメソッドは<see cref="UnitOfWork"/>、<see cref="Compensation"/>、既定の<see cref="D3FragmentsApplicationOptions"/>を使う<see cref="RetryOnConflictBehavior{TRequest, TResponse}"/>、<see cref="CompensationBehavior{TRequest, TResponse}"/>、<see cref="TransactionBehavior{TRequest, TResponse}"/>、<see cref="UnitOfWorkBehavior{TRequest, TResponse}"/>を適用する。アプリケーションが定義したPipeline Behaviorは適用しない。コマンドの変更はHandlerが成功した場合に保存され、Handlerが例外をスローした場合は破棄される（<see cref="ISaveChangesOnFailure"/>の<see cref="DomainException"/>を除く）。<see cref="ITransactionalCommand"/>の場合は、データベースも実行前の状態にロールバックされる。<see cref="IRetryOnConflict"/>は競合時にやり直す。リクエストが失敗した場合は、<see cref="Compensation"/>で登録した補償処理が呼び出される。ドメインイベントは保存時に発火し、<see cref="DispatchedEvents"/>で検証できる。</para>
    /// </remarks>
    /// <typeparam name="TRequest">
    ///     <para xml:lang="en">The type of the request.</para>
    ///     <para xml:lang="ja">リクエストの型。</para>
    /// </typeparam>
    /// <typeparam name="TResponse">
    ///     <para xml:lang="en">The type of the response.</para>
    ///     <para xml:lang="ja">レスポンスの型。</para>
    /// </typeparam>
    /// <param name="handler">
    ///     <para xml:lang="en">The handler under test.</para>
    ///     <para xml:lang="ja">テスト対象のHandler。</para>
    /// </param>
    /// <param name="request">
    ///     <para xml:lang="en">The request to handle.</para>
    ///     <para xml:lang="ja">処理するリクエスト。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">The response returned by the handler.</para>
    ///     <para xml:lang="ja">Handlerが返したレスポンス。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="handler"/> is <see langword="null"/>.</para>
    ///     <para xml:lang="ja"><paramref name="handler"/>が<see langword="null"/>の場合にスローされる。</para>
    /// </exception>
    protected async Task<TResponse> ExecuteAsync<TRequest, TResponse>(IRequestHandler<TRequest, TResponse> handler, TRequest request)
        where TRequest : IRequest<TResponse>
    {
        ArgumentNullException.ThrowIfNull(handler);
        var executor = new RequestExecutor<TRequest, TResponse>(handler, CreateBehaviors<TRequest, TResponse>(UnitOfWork, Compensation));
        try
        {
            return await executor.ExecuteAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DbContext.ChangeTracker.Clear();
        }
    }

    /// <summary>
    ///     <para xml:lang="en">Executes the handler in the same way as <see cref="ExecuteAsync{TRequest, TResponse}(IRequestHandler{TRequest, TResponse}, TRequest)"/>, and returns a <see cref="DomainException"/> as a failure result.</para>
    ///     <para xml:lang="ja"><see cref="ExecuteAsync{TRequest, TResponse}(IRequestHandler{TRequest, TResponse}, TRequest)"/>と同じ方法でHandlerを実行し、<see cref="DomainException"/>を失敗の結果として返す。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">Exceptions other than <see cref="DomainException"/> are thrown as they are.</para>
    ///     <para xml:lang="ja"><see cref="DomainException"/>以外の例外はそのままスローされる。</para>
    /// </remarks>
    /// <typeparam name="TRequest">
    ///     <para xml:lang="en">The type of the request.</para>
    ///     <para xml:lang="ja">リクエストの型。</para>
    /// </typeparam>
    /// <typeparam name="TResponse">
    ///     <para xml:lang="en">The type of the response.</para>
    ///     <para xml:lang="ja">レスポンスの型。</para>
    /// </typeparam>
    /// <param name="handler">
    ///     <para xml:lang="en">The handler under test.</para>
    ///     <para xml:lang="ja">テスト対象のHandler。</para>
    /// </param>
    /// <param name="request">
    ///     <para xml:lang="en">The request to handle.</para>
    ///     <para xml:lang="ja">処理するリクエスト。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">A success result that holds the response, or a failure result that holds the errors of the <see cref="DomainException"/>.</para>
    ///     <para xml:lang="ja">レスポンスを保持する成功の結果、または<see cref="DomainException"/>のエラーを保持する失敗の結果。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="handler"/> is <see langword="null"/>.</para>
    ///     <para xml:lang="ja"><paramref name="handler"/>が<see langword="null"/>の場合にスローされる。</para>
    /// </exception>
    protected async Task<Result<TResponse>> TryExecuteAsync<TRequest, TResponse>(IRequestHandler<TRequest, TResponse> handler, TRequest request)
        where TRequest : IRequest<TResponse>
    {
        try
        {
            return Result<TResponse>.Success(await ExecuteAsync(handler, request).ConfigureAwait(false));
        }
        catch (DomainException exception)
        {
            return Result<TResponse>.Failure(exception.Errors);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">Executes the handler of a command without a response in the same way as <see cref="ExecuteAsync{TRequest, TResponse}(IRequestHandler{TRequest, TResponse}, TRequest)"/>, and returns a <see cref="DomainException"/> as a failure result.</para>
    ///     <para xml:lang="ja">応答の無いコマンドのHandlerを<see cref="ExecuteAsync{TRequest, TResponse}(IRequestHandler{TRequest, TResponse}, TRequest)"/>と同じ方法で実行し、<see cref="DomainException"/>を失敗の結果として返す。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">Exceptions other than <see cref="DomainException"/> are thrown as they are.</para>
    ///     <para xml:lang="ja"><see cref="DomainException"/>以外の例外はそのままスローされる。</para>
    /// </remarks>
    /// <typeparam name="TRequest">
    ///     <para xml:lang="en">The type of the command.</para>
    ///     <para xml:lang="ja">コマンドの型。</para>
    /// </typeparam>
    /// <param name="handler">
    ///     <para xml:lang="en">The handler under test.</para>
    ///     <para xml:lang="ja">テスト対象のHandler。</para>
    /// </param>
    /// <param name="request">
    ///     <para xml:lang="en">The command to handle.</para>
    ///     <para xml:lang="ja">処理するコマンド。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">A success result, or a failure result that holds the errors of the <see cref="DomainException"/>.</para>
    ///     <para xml:lang="ja">成功の結果、または<see cref="DomainException"/>のエラーを保持する失敗の結果。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="handler"/> is <see langword="null"/>.</para>
    ///     <para xml:lang="ja"><paramref name="handler"/>が<see langword="null"/>の場合にスローされる。</para>
    /// </exception>
    protected async Task<Result> TryExecuteAsync<TRequest>(IRequestHandler<TRequest> handler, TRequest request)
        where TRequest : ICommand
    {
        try
        {
            await ExecuteAsync(handler, request).ConfigureAwait(false);
            return Result.Success();
        }
        catch (DomainException exception)
        {
            return Result.Failure(exception.Errors);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">Invokes the before-commit domain event handler, saves the changes with <see cref="UnitOfWork"/>, and clears the change tracker.</para>
    ///     <para xml:lang="ja">Commit前のドメインイベントハンドラーを呼び出し、<see cref="UnitOfWork"/>で変更を保存したうえで、ChangeTrackerをクリアする。</para>
    /// </summary>
    /// <remarks>
    ///     <para xml:lang="en">As in production, <see cref="CancellationToken.None"/> is passed to the handler. When the handler or the save throws an exception, the changes are discarded, data written to the database by the handler is rolled back, and the exception is thrown as it is. Domain events raised by the aggregates that the handler changed are recorded in <see cref="DispatchedEvents"/>, and their handlers are not invoked. An after-commit domain event handler does not save changes, so call its <c>HandleAsync</c> method directly.</para>
    ///     <para xml:lang="ja">本番と同じく、ハンドラーには<see cref="CancellationToken.None"/>を渡す。ハンドラーまたは保存が例外をスローした場合は、変更を破棄し、ハンドラーがデータベースに書き込んだ内容をロールバックしたうえで、例外をそのままスローする。ハンドラーが変更した集約が発行したドメインイベントは<see cref="DispatchedEvents"/>に記録され、そのハンドラーは呼び出されない。Commit後のドメインイベントハンドラーは変更を保存しないため、<c>HandleAsync</c>メソッドを直接呼び出すこと。</para>
    /// </remarks>
    /// <typeparam name="TEvent">
    ///     <para xml:lang="en">The type of the domain event.</para>
    ///     <para xml:lang="ja">ドメインイベントの型。</para>
    /// </typeparam>
    /// <param name="handler">
    ///     <para xml:lang="en">The handler under test.</para>
    ///     <para xml:lang="ja">テスト対象のハンドラー。</para>
    /// </param>
    /// <param name="domainEvent">
    ///     <para xml:lang="en">The domain event to handle.</para>
    ///     <para xml:lang="ja">処理するドメインイベント。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">A task that represents the asynchronous operation.</para>
    ///     <para xml:lang="ja">非同期操作を表すタスク。</para>
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <para xml:lang="en">Thrown when <paramref name="handler"/> is <see langword="null"/>.</para>
    ///     <para xml:lang="ja"><paramref name="handler"/>が<see langword="null"/>の場合にスローされる。</para>
    /// </exception>
    protected async Task HandleEventAsync<TEvent>(IBeforeCommitDomainEventHandler<TEvent> handler, TEvent domainEvent)
        where TEvent : IDomainEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        try
        {
            // 本番ではUnitOfWorkBehaviorの保存から呼ばれるため、ハンドラーと保存にはキャンセルできないトークンを渡す
            await UnitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    await handler.HandleAsync(domainEvent, ct).ConfigureAwait(false);
                    return await UnitOfWork.SaveChangesAsync(ct).ConfigureAwait(false);
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            DbContext.ChangeTracker.Clear();
        }
    }

    // 本番のAddD3FragmentsApplicationが登録するPipeline Behaviorと同じものを並べる（一致はテストで検証する）
    internal static IPipelineBehavior<TRequest, TResponse>[] CreateBehaviors<TRequest, TResponse>(IUnitOfWork unitOfWork, CompensationScope compensationScope)
        where TRequest : IRequest<TResponse>
        =>
        [
            new RetryOnConflictBehavior<TRequest, TResponse>(
                unitOfWork,
                Options.Create(new D3FragmentsApplicationOptions()),
                NullLogger<RetryOnConflictBehavior<TRequest, TResponse>>.Instance),
            new CompensationBehavior<TRequest, TResponse>(
                compensationScope,
                unitOfWork,
                Options.Create(new D3FragmentsApplicationOptions()),
                NullLogger<CompensationBehavior<TRequest, TResponse>>.Instance),
            new TransactionBehavior<TRequest, TResponse>(unitOfWork),
            new UnitOfWorkBehavior<TRequest, TResponse>(unitOfWork),
        ];

    /// <summary>
    ///     <para xml:lang="en">Verifies that the database contains an entity that matches the predicate.</para>
    ///     <para xml:lang="ja">条件に一致するエンティティがデータベースに存在することを検証する。</para>
    /// </summary>
    /// <typeparam name="TEntity">
    ///     <para xml:lang="en">The type of the entity.</para>
    ///     <para xml:lang="ja">エンティティの型。</para>
    /// </typeparam>
    /// <param name="predicate">
    ///     <para xml:lang="en">The condition translated into SQL.</para>
    ///     <para xml:lang="ja">SQLに変換される検索条件。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">A task that represents the asynchronous operation.</para>
    ///     <para xml:lang="ja">非同期操作を表すタスク。</para>
    /// </returns>
    protected async Task AssertEntityExistsAsync<TEntity>(Expression<Func<TEntity, bool>> predicate)
        where TEntity : class
    {
        Assert.True(await DbContext.Set<TEntity>().AnyAsync(predicate, TestContext.Current.CancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    ///     <para xml:lang="en">Verifies that the database contains no entity that matches the predicate.</para>
    ///     <para xml:lang="ja">条件に一致するエンティティがデータベースに存在しないことを検証する。</para>
    /// </summary>
    /// <typeparam name="TEntity">
    ///     <para xml:lang="en">The type of the entity.</para>
    ///     <para xml:lang="ja">エンティティの型。</para>
    /// </typeparam>
    /// <param name="predicate">
    ///     <para xml:lang="en">The condition translated into SQL.</para>
    ///     <para xml:lang="ja">SQLに変換される検索条件。</para>
    /// </param>
    /// <returns>
    ///     <para xml:lang="en">A task that represents the asynchronous operation.</para>
    ///     <para xml:lang="ja">非同期操作を表すタスク。</para>
    /// </returns>
    protected async Task AssertEntityNotExistsAsync<TEntity>(Expression<Func<TEntity, bool>> predicate)
        where TEntity : class
    {
        Assert.False(await DbContext.Set<TEntity>().AnyAsync(predicate, TestContext.Current.CancellationToken).ConfigureAwait(false));
    }

    // テストのトランザクションの中では新しいトランザクションを開始できないため、トランザクションをセーブポイントで再現する
    private sealed class SavepointUnitOfWork : IUnitOfWork, IDomainEventDispatchStrategy
    {
        private const string SavepointName = "d3fragments_transactional_command";

        private readonly TDbContext _dbContext;
        private readonly SpyDomainEventDispatcher _dispatcher;
        private readonly EfUnitOfWork<TDbContext> _inner;

        // セーブポイントの中で保存したイベント。本番のCommit後と同じく、処理が成功してから配信する
        private List<IDomainEvent>? _pendingEvents;

        public SavepointUnitOfWork(TDbContext dbContext, SpyDomainEventDispatcher dispatcher)
        {
            _dbContext = dbContext;
            _dispatcher = dispatcher;
            _inner = new EfUnitOfWork<TDbContext>(
                dbContext,
                dispatcher,
                this,
                NullLogger<EfUnitOfWork<TDbContext>>.Instance,
                Options.Create(new D3FragmentsApplicationOptions()));
        }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => _inner.SaveChangesAsync(cancellationToken);

        public void DiscardChanges() => _inner.DiscardChanges();

        public async Task<TResponse> ExecuteInTransactionAsync<TResponse>(
            Func<CancellationToken, Task<TResponse>> action,
            CancellationToken cancellationToken)
        {
            // 本番のEfUnitOfWorkと同じく入れ子を拒否する。許すと内側のセーブポイントと保留中のイベントで外側の状態を上書きしてしまう
            if (_pendingEvents is not null)
            {
                throw new InvalidOperationException(ExceptionMessages.InvalidOperationException_TransactionAlreadyStarted);
            }

            var transaction = _dbContext.Database.CurrentTransaction!;
            await transaction.CreateSavepointAsync(SavepointName, cancellationToken).ConfigureAwait(false);
            _pendingEvents = [];
            TResponse response;
            try
            {
                response = await action(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                _pendingEvents = null;
                _inner.DiscardChanges();
                await transaction.RollbackToSavepointAsync(SavepointName, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            var events = _pendingEvents;
            _pendingEvents = null;
            await DispatchAsync(events).ConfigureAwait(false);
            return response;
        }

        public Task PrepareAsync(DbContext dbContext, IReadOnlyList<IDomainEvent> events, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DispatchAfterCommitAsync(IReadOnlyList<IDomainEvent> events, CancellationToken cancellationToken)
        {
            if (_pendingEvents is null)
            {
                return DispatchAsync(events);
            }

            _pendingEvents.AddRange(events);
            return Task.CompletedTask;
        }

        private async Task DispatchAsync(IEnumerable<IDomainEvent> events)
        {
            foreach (var domainEvent in events)
            {
                await _dispatcher.DispatchAfterCommitAsync(domainEvent).ConfigureAwait(false);
            }
        }
    }
}
