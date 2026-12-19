using D3Fragments.Application;
using D3Fragments.EFCore;
using D3Fragments.Testing.EFCore.Tests;

using DotNet.Testcontainers.Containers;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Testcontainers.PostgreSql;

using Xunit.Sdk;

[assembly: AssemblyFixture(typeof(PostgreSqlFixture))]

namespace D3Fragments.Testing.EFCore.Tests;

public sealed record OrderPlaced(UuidV7 OrderId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OrderRenamed(UuidV7 OrderId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed class Order : AggregateRoot
{
    private Order(string name)
    {
        Name = name;
    }

    public string Name { get; private set; }

    public static Order Place(string name)
    {
        var order = new Order(name);
        order.AddDomainEvent(new OrderPlaced(order.Id, TestTime.Now));
        return order;
    }

    public void Rename(string name)
    {
        Name = name;
        AddDomainEvent(new OrderRenamed(Id, TestTime.Now));
    }
}

public sealed class TestDbContext(DbContextOptions<TestDbContext> options) : D3DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
}

public sealed class OrderRepository(TestDbContext dbContext) : RepositoryBase<TestDbContext, Order>(dbContext)
{
    // 即時の操作の前に、追跡中の変更をデータベースへ書き込む
    public Task<int> FlushAsync(CancellationToken cancellationToken) => ExecuteImmediateAsync(_ => Task.FromResult(0), cancellationToken);
}

public sealed record PlaceOrderCommand(string Name) : ICommand<UuidV7>;

public sealed class PlaceOrderHandler(OrderRepository repository) : IRequestHandler<PlaceOrderCommand, UuidV7>
{
    public Task<UuidV7> HandleAsync(PlaceOrderCommand request, CancellationToken cancellationToken)
    {
        var order = Order.Place(request.Name);
        repository.Add(order);
        return Task.FromResult(order.Id);
    }
}

// 外部のステップを補償と組にして実行し、集約を追加してから、指定があれば失敗するCommand
public sealed record PlaceOrderWithStepCommand(string Name) : ICommand, ITransactionalCommand;

public sealed class PlaceOrderWithStepHandler(OrderRepository repository, CompensationScope compensation, Exception? exception = null)
    : IRequestHandler<PlaceOrderWithStepCommand>
{
    public List<string> Compensated { get; } = [];

    public async Task HandleAsync(PlaceOrderWithStepCommand request, CancellationToken cancellationToken)
    {
        await compensation.StepAsync(_ => Task.FromResult($"receipt-{request.Name}"), (id, _) =>
        {
            Compensated.Add(id);
            return Task.CompletedTask;
        }, cancellationToken);
        repository.Add(Order.Place(request.Name));
        await repository.FlushAsync(cancellationToken);
        if (exception is not null)
        {
            throw exception;
        }
    }
}

// 追加した集約を即時の操作でデータベースへ書き込んでから失敗するCommand
public sealed record FailingTransactionalCommand(string Name) : ICommand, ITransactionalCommand;

public sealed record FailingCommand(string Name) : ICommand;

public sealed class FailingTransactionalHandler(OrderRepository repository, Exception exception) : IRequestHandler<FailingTransactionalCommand>
{
    public async Task HandleAsync(FailingTransactionalCommand request, CancellationToken cancellationToken)
    {
        repository.Add(Order.Place(request.Name));
        await repository.FlushAsync(cancellationToken);
        throw exception;
    }
}

public sealed class FailingHandler(OrderRepository repository, Exception exception) : IRequestHandler<FailingCommand>
{
    public Task HandleAsync(FailingCommand request, CancellationToken cancellationToken)
    {
        repository.Add(Order.Place(request.Name));
        throw exception;
    }
}

public sealed record RenameOrderCommand(UuidV7 OrderId, string Name) : ICommand, ITransactionalCommand;

public sealed class RenameOrderHandler(OrderRepository repository) : IRequestHandler<RenameOrderCommand>
{
    public async Task HandleAsync(RenameOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await repository.FindAsync(request.OrderId, cancellationToken) ?? throw new InvalidOperationException();
        order.Rename(request.Name);
    }
}

// 集約を追加し、即時の操作で書き込んでからドメインの失敗をスローする、失敗しても保存するCommand
public sealed record SaveOnFailureCommand(string Name) : ICommand, ITransactionalCommand, ISaveChangesOnFailure;

public sealed class SaveOnFailureHandler(OrderRepository repository) : IRequestHandler<SaveOnFailureCommand>
{
    public async Task HandleAsync(SaveOnFailureCommand request, CancellationToken cancellationToken)
    {
        repository.Add(Order.Place(request.Name));
        await repository.FlushAsync(cancellationToken);
        repository.Add(Order.Place(request.Name + "-unflushed"));
        throw new DomainException(Error.Validation("failed"));
    }
}

public sealed record RetryRenameOrderCommand(UuidV7 OrderId, string Name) : ICommand, IRetryOnConflict;

// 最初の実行だけ、読み込んだ後に別の更新があったようにVersionを進めて、保存時に競合させる
public sealed class RetryRenameOrderHandler(TestDbContext dbContext) : IRequestHandler<RetryRenameOrderCommand>
{
    public int CallCount { get; private set; }

    public async Task HandleAsync(RetryRenameOrderCommand request, CancellationToken cancellationToken)
    {
        CallCount++;
        var order = await new OrderRepository(dbContext).FindAsync(request.OrderId, cancellationToken) ?? throw new InvalidOperationException();
        if (CallCount == 1)
        {
            await dbContext.Orders
                .Where(x => x.Id == request.OrderId)
                .ExecuteUpdateAsync(x => x.SetProperty(o => o.Version, o => o.Version + 1), cancellationToken);
        }

        order.Rename(request.Name);
    }
}

public sealed class RenameOnPlacedHandler(OrderRepository repository, string name, Exception? exception = null)
    : IBeforeCommitDomainEventHandler<OrderPlaced>
{
    public CancellationToken ReceivedToken { get; private set; }

    public async Task HandleAsync(OrderPlaced domainEvent, CancellationToken cancellationToken)
    {
        ReceivedToken = cancellationToken;
        var order = await repository.FindAsync(domainEvent.OrderId, cancellationToken) ?? throw new InvalidOperationException();
        order.Rename(name);
        if (exception is not null)
        {
            throw exception;
        }
    }
}

// 集約を即時の操作でデータベースへ書き込んでから失敗するハンドラー
public sealed class FlushThenFailOnPlacedHandler(OrderRepository repository, string name) : IBeforeCommitDomainEventHandler<OrderPlaced>
{
    public async Task HandleAsync(OrderPlaced domainEvent, CancellationToken cancellationToken)
    {
        repository.Add(Order.Place(name));
        await repository.FlushAsync(cancellationToken);
        throw new DomainException(Error.Validation("e"));
    }
}

// Queryで保存されないことを確認するため、あえて集約を追加するQuery
public sealed record AddingQuery(string Name) : IQuery<UuidV7>;

public sealed class AddingQueryHandler(OrderRepository repository) : IRequestHandler<AddingQuery, UuidV7>
{
    public Task<UuidV7> HandleAsync(AddingQuery request, CancellationToken cancellationToken)
    {
        var order = Order.Place(request.Name);
        repository.Add(order);
        return Task.FromResult(order.Id);
    }
}

public sealed class PostgreSqlFixture : DatabaseContainerFixture<TestDbContext>
{
    protected override IDatabaseContainer CreateContainer() => new PostgreSqlBuilder("postgres:18-alpine").Build();

    public override TestDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<TestDbContext>().UseNpgsql(ConnectionString).Options);
}

public sealed class TransactionalTestBaseTests(PostgreSqlFixture fixture)
    : TransactionalTestBase<TestDbContext, PostgreSqlFixture>(fixture)
{
    [Fact]
    public async Task SeedAsync_保存したデータを検証でき_ドメインイベントは発火しない()
    {
        var order = Order.Place(TestData.Unique("seed"));

        await SeedAsync(order);

        await AssertEntityExistsAsync<Order>(x => x.Id == order.Id);
        DomainEventAssert.NotRaised<OrderPlaced>(order);
        Assert.Empty(DispatchedEvents);
    }

    [Fact]
    public async Task ExecuteAsync_コマンドの変更を保存し発火したイベントを記録する()
    {
        var name = TestData.Unique("command");

        var id = await ExecuteAsync(new PlaceOrderHandler(new OrderRepository(DbContext)), new PlaceOrderCommand(name));

        await AssertEntityExistsAsync<Order>(x => x.Id == id && x.Name == name);
        Assert.Equal(id, DomainEventAssert.Raised<OrderPlaced>(DispatchedEvents).OrderId);
    }

    [Fact]
    public async Task ExecuteAsync_クエリでは変更を保存しない()
    {
        var id = await ExecuteAsync(new AddingQueryHandler(new OrderRepository(DbContext)), new AddingQuery(TestData.Unique("query")));

        await AssertEntityNotExistsAsync<Order>(x => x.Id == id);
        Assert.Empty(DispatchedEvents);
    }

    [Fact]
    public async Task テスト終了時に変更がロールバックされる()
    {
        var name = TestData.Unique("rollback");
        var other = new SeedOnlyTest(Fixture);
        await other.InitializeAsync();
        await other.SeedOrderAsync(name);
        await other.DisposeAsync();

        await AssertEntityNotExistsAsync<Order>(x => x.Name == name);
    }

    [Fact]
    public async Task DisposeAsync_DbContextを破棄し2回呼んでも例外にならない()
    {
        var other = new SeedOnlyTest(Fixture);
        await other.InitializeAsync();

        await other.DisposeAsync();
        await other.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => other.Context.Model);
    }

    [Fact]
    public async Task AssertEntityExistsAsync_該当するデータがない場合は失敗する()
    {
        var name = TestData.Unique("missing");

        await Assert.ThrowsAnyAsync<XunitException>(() => AssertEntityExistsAsync<Order>(x => x.Name == name));
    }

    [Fact]
    public async Task AssertEntityNotExistsAsync_該当するデータがある場合は失敗する()
    {
        var order = Order.Place(TestData.Unique("exists"));
        await SeedAsync(order);

        await Assert.ThrowsAnyAsync<XunitException>(() => AssertEntityNotExistsAsync<Order>(x => x.Id == order.Id));
    }

    [Fact]
    public async Task SeedAsync_保存後に変更追跡をクリアする()
    {
        await SeedAsync(Order.Place(TestData.Unique("seed")));

        Assert.Empty(DbContext.ChangeTracker.Entries());
    }

    [Fact]
    public async Task ExecuteAsync_実行後に変更追跡をクリアする()
    {
        await ExecuteAsync(new PlaceOrderHandler(new OrderRepository(DbContext)), new PlaceOrderCommand(TestData.Unique("command")));
        Assert.Empty(DbContext.ChangeTracker.Entries());

        // クエリで追加された未保存の変更も破棄され、後続の保存に混ざらない
        await ExecuteAsync(new AddingQueryHandler(new OrderRepository(DbContext)), new AddingQuery(TestData.Unique("query")));
        Assert.Empty(DbContext.ChangeTracker.Entries());
    }

    [Fact]
    public async Task ExecuteAsync_トランザクション付きのコマンドの変更を保存する()
    {
        var order = Order.Place(TestData.Unique("before"));
        await SeedAsync(order);
        var name = TestData.Unique("after");

        await ExecuteAsync(new RenameOrderHandler(new OrderRepository(DbContext)), new RenameOrderCommand(order.Id, name));

        await AssertEntityExistsAsync<Order>(x => x.Id == order.Id && x.Name == name);
        Assert.Equal(order.Id, DomainEventAssert.Raised<OrderRenamed>(DispatchedEvents).OrderId);
    }

    [Fact]
    public async Task ExecuteAsync_例外の場合は変更を破棄して例外をスローする()
    {
        var name = TestData.Unique("failing");
        var exception = new InvalidOperationException();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ExecuteAsync(new FailingHandler(new OrderRepository(DbContext), exception), new FailingCommand(name)));

        Assert.Same(exception, thrown);
        Assert.Empty(DbContext.ChangeTracker.Entries());
        // 破棄した変更が後続の保存に混ざらない
        await UnitOfWork.SaveChangesAsync(TestContext.Current.CancellationToken);
        await AssertEntityNotExistsAsync<Order>(x => x.Name == name);
        Assert.Empty(DispatchedEvents);
    }

    [Fact]
    public async Task ExecuteAsync_トランザクション付きのコマンドが失敗した場合はデータベースへの書き込みもロールバックする()
    {
        var seeded = Order.Place(TestData.Unique("seeded"));
        await SeedAsync(seeded);
        var name = TestData.Unique("failing");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ExecuteAsync(new FailingTransactionalHandler(new OrderRepository(DbContext), new InvalidOperationException()), new FailingTransactionalCommand(name)));

        await AssertEntityNotExistsAsync<Order>(x => x.Name == name);
        // 実行前のデータは残り、テストのトランザクションは引き続き使える
        await AssertEntityExistsAsync<Order>(x => x.Id == seeded.Id);
        Assert.Empty(DispatchedEvents);
    }

    [Fact]
    public async Task ExecuteAsync_トランザクション付きのコマンドを続けて実行できる()
    {
        var first = TestData.Unique("first");
        var second = TestData.Unique("second");

        await Assert.ThrowsAsync<DomainException>(
            () => ExecuteAsync(new FailingTransactionalHandler(new OrderRepository(DbContext), new DomainException(Error.Validation("e"))), new FailingTransactionalCommand(first)));
        await Assert.ThrowsAsync<DomainException>(
            () => ExecuteAsync(new FailingTransactionalHandler(new OrderRepository(DbContext), new DomainException(Error.Validation("e"))), new FailingTransactionalCommand(second)));

        await AssertEntityNotExistsAsync<Order>(x => x.Name == first || x.Name == second);
    }

    [Fact]
    public async Task ExecuteAsync_失敗しても保存するトランザクション付きのコマンドはドメイン例外でも変更をCommitする()
    {
        var name = TestData.Unique("save-on-failure");

        await Assert.ThrowsAsync<DomainException>(
            () => ExecuteAsync(new SaveOnFailureHandler(new OrderRepository(DbContext)), new SaveOnFailureCommand(name)));

        await AssertEntityExistsAsync<Order>(x => x.Name == name);
        await AssertEntityExistsAsync<Order>(x => x.Name == name + "-unflushed");
        Assert.Equal(2, DispatchedEvents.OfType<OrderPlaced>().Count());
    }

    [Fact]
    public async Task ExecuteAsync_競合時にやり直すコマンドは保存時の競合でやり直す()
    {
        var order = Order.Place(TestData.Unique("before"));
        await SeedAsync(order);
        var name = TestData.Unique("after");
        var handler = new RetryRenameOrderHandler(DbContext);

        await ExecuteAsync(handler, new RetryRenameOrderCommand(order.Id, name));

        Assert.Equal(2, handler.CallCount);
        await AssertEntityExistsAsync<Order>(x => x.Id == order.Id && x.Name == name);
        Assert.Single(DispatchedEvents.OfType<OrderRenamed>());
    }

    [Fact]
    public async Task ExecuteAsync_失敗した場合はCompensationで登録した補償を呼び出し変更をロールバックする()
    {
        var name = TestData.Unique("compensated");
        var handler = new PlaceOrderWithStepHandler(new OrderRepository(DbContext), Compensation, new InvalidOperationException());

        await Assert.ThrowsAsync<InvalidOperationException>(() => ExecuteAsync(handler, new PlaceOrderWithStepCommand(name)));

        Assert.Equal([$"receipt-{name}"], handler.Compensated);
        await AssertEntityNotExistsAsync<Order>(x => x.Name == name);
    }

    [Fact]
    public async Task ExecuteAsync_成功した場合はCompensationで登録した補償を呼び出さない()
    {
        var name = TestData.Unique("committed");
        var handler = new PlaceOrderWithStepHandler(new OrderRepository(DbContext), Compensation);

        await ExecuteAsync(handler, new PlaceOrderWithStepCommand(name));

        Assert.Empty(handler.Compensated);
        await AssertEntityExistsAsync<Order>(x => x.Name == name);
    }

    [Fact]
    public async Task TryExecuteAsync_成功の場合はレスポンスを返す()
    {
        var name = TestData.Unique("command");

        var result = await TryExecuteAsync(new PlaceOrderHandler(new OrderRepository(DbContext)), new PlaceOrderCommand(name));

        var id = ResultAssert.IsSuccess(result);
        await AssertEntityExistsAsync<Order>(x => x.Id == id && x.Name == name);
    }

    [Fact]
    public async Task TryExecuteAsync_ドメイン例外の場合はエラーを返し変更をロールバックする()
    {
        var name = TestData.Unique("failing");
        var error = Error.Conflict("conflict");

        var result = await TryExecuteAsync(
            new FailingTransactionalHandler(new OrderRepository(DbContext), new DomainException(error)), new FailingTransactionalCommand(name));

        Assert.Same(error, Assert.Single(ResultAssert.IsFailure(result)));
        await AssertEntityNotExistsAsync<Order>(x => x.Name == name);
    }

    [Fact]
    public async Task TryExecuteAsync_ドメイン例外以外はそのままスローする()
    {
        var handler = new FailingHandler(new OrderRepository(DbContext), new InvalidOperationException());

        await Assert.ThrowsAsync<InvalidOperationException>(() => TryExecuteAsync(handler, new FailingCommand(TestData.Unique("failing"))));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => TryExecuteAsync<FailingCommand, Unit>(handler, new FailingCommand(TestData.Unique("failing"))));
    }

    [Fact]
    public async Task TryExecuteAsync_応答の無いコマンドの成功と失敗を返す()
    {
        var order = Order.Place(TestData.Unique("before"));
        await SeedAsync(order);
        var name = TestData.Unique("after");
        var error = Error.Validation("invalid");

        ResultAssert.IsSuccess(await TryExecuteAsync(new RenameOrderHandler(new OrderRepository(DbContext)), new RenameOrderCommand(order.Id, name)));
        var failure = await TryExecuteAsync(new FailingHandler(new OrderRepository(DbContext), new DomainException(error)), new FailingCommand(TestData.Unique("failing")));

        await AssertEntityExistsAsync<Order>(x => x.Id == order.Id && x.Name == name);
        Assert.Same(error, Assert.Single(ResultAssert.IsFailure(failure)));
    }

    [Fact]
    public async Task HandleEventAsync_ハンドラの変更を保存し発火したイベントを記録する()
    {
        var order = Order.Place(TestData.Unique("before"));
        await SeedAsync(order);
        var name = TestData.Unique("after");

        await HandleEventAsync(new RenameOnPlacedHandler(new OrderRepository(DbContext), name), new OrderPlaced(order.Id, TestTime.Now));

        await AssertEntityExistsAsync<Order>(x => x.Id == order.Id && x.Name == name);
        Assert.Equal(order.Id, DomainEventAssert.Raised<OrderRenamed>(DispatchedEvents).OrderId);
        Assert.Empty(DbContext.ChangeTracker.Entries());
    }

    [Fact]
    public async Task HandleEventAsync_本番と同じくキャンセルできないトークンをハンドラに渡す()
    {
        var order = Order.Place(TestData.Unique("before"));
        await SeedAsync(order);
        var handler = new RenameOnPlacedHandler(new OrderRepository(DbContext), TestData.Unique("after"));

        await HandleEventAsync(handler, new OrderPlaced(order.Id, TestTime.Now));

        Assert.False(handler.ReceivedToken.CanBeCanceled);
    }

    [Fact]
    public async Task HandleEventAsync_失敗した場合はハンドラが即時の操作で書き込んだ内容もロールバックする()
    {
        var name = TestData.Unique("flushed");

        await Assert.ThrowsAsync<DomainException>(
            () => HandleEventAsync(new FlushThenFailOnPlacedHandler(new OrderRepository(DbContext), name), new OrderPlaced(UuidV7.NewUuidV7(), TestTime.Now)));

        await AssertEntityNotExistsAsync<Order>(x => x.Name == name);
    }

    [Fact]
    public async Task UnitOfWork_トランザクションの中で保存したイベントは処理が成功してから記録する()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var failed = TestData.Unique("failed");
        var succeeded = TestData.Unique("succeeded");

        await Assert.ThrowsAsync<InvalidOperationException>(() => UnitOfWork.ExecuteInTransactionAsync<int>(
            async ct =>
            {
                DbContext.Add(Order.Place(failed));
                await UnitOfWork.SaveChangesAsync(ct);
                throw new InvalidOperationException();
            },
            cancellationToken));

        Assert.Empty(DispatchedEvents);
        await AssertEntityNotExistsAsync<Order>(x => x.Name == failed);

        var savedEventsInScope = -1;
        await UnitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                DbContext.Add(Order.Place(succeeded));
                var affected = await UnitOfWork.SaveChangesAsync(ct);
                savedEventsInScope = DispatchedEvents.Count;
                return affected;
            },
            cancellationToken);

        Assert.Equal(0, savedEventsInScope);
        DomainEventAssert.Raised<OrderPlaced>(DispatchedEvents);
    }

    [Fact]
    public async Task UnitOfWork_トランザクションの中で保存した後に失敗した場合はイベントを集約に残す()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var order = Order.Place(TestData.Unique("retried"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => UnitOfWork.ExecuteInTransactionAsync<int>(
            async ct =>
            {
                DbContext.Add(order);
                await UnitOfWork.SaveChangesAsync(ct);
                throw new InvalidOperationException();
            },
            cancellationToken));

        DomainEventAssert.Raised<OrderPlaced>(order);

        // 本番と同じく、失敗した後に同じ集約を保存し直すとイベントが発火する
        await UnitOfWork.ExecuteInTransactionAsync(
            ct =>
            {
                DbContext.Add(order);
                return UnitOfWork.SaveChangesAsync(ct);
            },
            cancellationToken);

        DomainEventAssert.Raised<OrderPlaced>(DispatchedEvents);
        DomainEventAssert.NotRaised<OrderPlaced>(order);
    }

    [Fact]
    public async Task HandleEventAsync_例外の場合は変更を破棄して例外をスローする()
    {
        var before = TestData.Unique("before");
        var order = Order.Place(before);
        await SeedAsync(order);
        var exception = new DomainException(Error.Validation("e"));

        var thrown = await Assert.ThrowsAsync<DomainException>(
            () => HandleEventAsync(new RenameOnPlacedHandler(new OrderRepository(DbContext), TestData.Unique("after"), exception), new OrderPlaced(order.Id, TestTime.Now)));

        Assert.Same(exception, thrown);
        Assert.Empty(DbContext.ChangeTracker.Entries());
        await UnitOfWork.SaveChangesAsync(TestContext.Current.CancellationToken);
        await AssertEntityExistsAsync<Order>(x => x.Id == order.Id && x.Name == before);
        Assert.Empty(DispatchedEvents);
    }

    [Fact]
    public void ExecuteAsyncで適用するPipelineBehaviorは本番で登録されるものと一致する()
    {
        var registered = new ServiceCollection()
            .AddD3FragmentsApplication([typeof(DomainEventAssert).Assembly])
            .Where(x => x.ServiceType == typeof(IPipelineBehavior<,>))
            .Select(x => x.ImplementationType!)
            .ToHashSet();

        var applied = CreateBehaviors<PlaceOrderCommand, UuidV7>(UnitOfWork, Compensation)
            .Select(x => x.GetType().GetGenericTypeDefinition())
            .ToHashSet();

        Assert.Equal(registered, applied);
    }

    [Fact]
    public async Task UnitOfWork_トランザクションの入れ子は例外になり外側の書き込みはロールバックされる()
    {
        var outer = TestData.Unique("outer");

        await Assert.ThrowsAsync<InvalidOperationException>(() => UnitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                DbContext.Add(Order.Place(outer));
                await UnitOfWork.SaveChangesAsync(ct);
                await ExecuteAsync(new RenameOrderHandler(new OrderRepository(DbContext)), new RenameOrderCommand(UuidV7.NewUuidV7(), "inner"));
                return 0;
            },
            TestContext.Current.CancellationToken));

        await AssertEntityNotExistsAsync<Order>(x => x.Name == outer);
        Assert.Empty(DispatchedEvents);
    }

    [Fact]
    public async Task 不正な引数は例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => new SeedOnlyTest(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => ExecuteAsync<PlaceOrderCommand, UuidV7>(null!, new PlaceOrderCommand("x")));
        await Assert.ThrowsAsync<ArgumentNullException>(() => TryExecuteAsync<PlaceOrderCommand, UuidV7>(null!, new PlaceOrderCommand("x")));
        await Assert.ThrowsAsync<ArgumentNullException>(() => TryExecuteAsync<RenameOrderCommand>(null!, new RenameOrderCommand(UuidV7.NewUuidV7(), "x")));
        await Assert.ThrowsAsync<ArgumentNullException>(() => HandleEventAsync<OrderPlaced>(null!, new OrderPlaced(UuidV7.NewUuidV7(), TestTime.Now)));
    }

    private sealed class SeedOnlyTest(PostgreSqlFixture fixture)
        : TransactionalTestBase<TestDbContext, PostgreSqlFixture>(fixture)
    {
        public TestDbContext Context => DbContext;

        public Task SeedOrderAsync(string name) => SeedAsync(Order.Place(name));
    }
}
