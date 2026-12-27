using D3Fragments.Application;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace D3Fragments.EFCore.Tests;

internal sealed record DeleteOnceCommand(UuidV7 Id) : ICommand;

internal sealed record DeleteOnceWithRetryCommand(UuidV7 Id) : ICommand, IRetryOnConflict;

internal sealed class DeletableItem : AggregateRoot
{
    public DeletionToken<DeletableItem> IssueDeletionToken() => IssueDeletionToken(this);
}

internal sealed class DeletableItemDbContext(DbContextOptions<DeletableItemDbContext> options) : D3DbContext(options)
{
    public DbSet<DeletableItem> Items => Set<DeletableItem>();
}

internal sealed class DeletableItemRepository(DeletableItemDbContext dbContext) : RepositoryBase<DeletableItemDbContext, DeletableItem>(dbContext);

// ガイドの「先に削除されていたら何もしない」の書き方を確認する
public sealed class DeleteAlreadyDeletedAggregateTests : IAsyncDisposable
{
    private sealed class Recorder
    {
        public int HandlerCalls { get; set; }
    }

    private sealed class DeleteOnceHandler(DeletableItemRepository items, IServiceScopeFactory scopes, Recorder recorder)
        : IRequestHandler<DeleteOnceCommand>, IRequestHandler<DeleteOnceWithRetryCommand>
    {
        public Task HandleAsync(DeleteOnceCommand request, CancellationToken cancellationToken) => DeleteAsync(request.Id, cancellationToken);

        public Task HandleAsync(DeleteOnceWithRetryCommand request, CancellationToken cancellationToken) => DeleteAsync(request.Id, cancellationToken);

        private async Task DeleteAsync(UuidV7 id, CancellationToken cancellationToken)
        {
            recorder.HandlerCalls++;
            var item = await items.FindAsync(id, cancellationToken);
            if (item is null)
            {
                return;
            }

            // 取得してから保存するまでの間に、他の処理が削除した状況にする
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<DeletableItemDbContext>().Items.ExecuteDeleteAsync(cancellationToken);

            items.Delete(item.IssueDeletionToken());
        }
    }

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Recorder _recorder = new();
    private readonly ServiceProvider _provider;

    public DeleteAlreadyDeletedAggregateTests()
    {
        _connection.Open();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_recorder);
        services.AddD3FragmentsApplication([typeof(D3DbContext).Assembly]);
        services.AddScoped<IRequestHandler<DeleteOnceCommand, Unit>, DeleteOnceHandler>();
        services.AddScoped<IRequestHandler<DeleteOnceWithRetryCommand, Unit>, DeleteOnceHandler>();
        services.AddScoped<DeletableItemRepository>();
        services.AddD3FragmentsEFCore<DeletableItemDbContext>([typeof(D3DbContext).Assembly], db => db.UseSqlite(_connection));
        _provider = services.BuildServiceProvider(validateScopes: true);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task<UuidV7> SeedAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DeletableItemDbContext>();
        await dbContext.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        var item = new DeletableItem();
        dbContext.Items.Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return item.Id;
    }

    private async Task ExecuteAsync<TRequest>(TRequest request)
        where TRequest : IRequest<Unit>
    {
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IRequestExecutor<TRequest, Unit>>().ExecuteAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task IRetryOnConflictのCommandは_取得後に他の処理が削除しても_やり直して何もせずに終了する()
    {
        var id = await SeedAsync();

        await ExecuteAsync(new DeleteOnceWithRetryCommand(id));

        Assert.Equal(2, _recorder.HandlerCalls);
    }

    [Fact]
    public async Task IRetryOnConflictでないCommandは_取得後に他の処理が削除すると_競合の例外を送出する()
    {
        var id = await SeedAsync();

        await Assert.ThrowsAsync<ConcurrencyConflictOccurredException>(() => ExecuteAsync(new DeleteOnceCommand(id)));

        Assert.Equal(1, _recorder.HandlerCalls);
    }
}
