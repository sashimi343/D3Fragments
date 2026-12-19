using System.Data.Common;

using D3Fragments.Application;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace D3Fragments.EFCore.Tests;

internal sealed record AddEntityCommand : ICommand;

internal sealed record AddEntityTransactionalCommand : ICommand, ITransactionalCommand;

internal sealed class RetryTestDbContext(DbContextOptions<RetryTestDbContext> options) : D3DbContext(options)
{
    public DbSet<TestEntity> Entities => Set<TestEntity>();
}

public sealed class ExecutionStrategyBehaviorTests : IAsyncDisposable
{
    private sealed class TransientTestException : Exception;

    // 一時的な障害としてTransientTestExceptionだけをやり直す、テスト用のstrategy
    private sealed class TestRetryingStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, maxRetryCount: 3, maxRetryDelay: TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is TransientTestException;
    }

    // 指定した回数だけ、INSERTの実行時に一時的な障害を起こす
    private sealed class FailingInsertInterceptor : DbCommandInterceptor
    {
        public int RemainingFailures { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("INSERT", StringComparison.Ordinal) && RemainingFailures > 0)
            {
                RemainingFailures--;
                throw new TransientTestException();
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class Recorder
    {
        public int HandlerCalls { get; set; }

        public int Compensations { get; set; }
    }

    // Handlerの実行ごとに、DBを読んでからエンティティを追加し、補償処理を登録する
    private sealed class AddEntityHandler(RetryTestDbContext dbContext, CompensationScope compensation, Recorder recorder)
        : IRequestHandler<AddEntityCommand>, IRequestHandler<AddEntityTransactionalCommand>
    {
        public Task HandleAsync(AddEntityCommand request, CancellationToken cancellationToken) => HandleAsync(cancellationToken);

        public Task HandleAsync(AddEntityTransactionalCommand request, CancellationToken cancellationToken) => HandleAsync(cancellationToken);

        private async Task HandleAsync(CancellationToken cancellationToken)
        {
            recorder.HandlerCalls++;
            var count = await dbContext.Entities.CountAsync(cancellationToken);
            await compensation.StepAsync(_ => Task.CompletedTask, _ => { recorder.Compensations++; return Task.CompletedTask; }, cancellationToken);
            dbContext.Entities.Add(new TestEntity(count));
        }
    }

    private sealed class NoopUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => Task.FromResult(0);

        public Task<TResponse> ExecuteInTransactionAsync<TResponse>(Func<CancellationToken, Task<TResponse>> action, CancellationToken cancellationToken) =>
            action(cancellationToken);

        public void DiscardChanges()
        {
        }
    }

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FailingInsertInterceptor _interceptor = new();
    private readonly Recorder _recorder = new();

    public ExecutionStrategyBehaviorTests()
    {
        _connection.Open();
    }

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();

    private ServiceProvider CreateServices(bool retryOnFailure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_recorder);
        services.AddD3FragmentsApplication([typeof(D3DbContext).Assembly]);
        services.AddScoped<IRequestHandler<AddEntityCommand, Unit>, AddEntityHandler>();
        services.AddScoped<IRequestHandler<AddEntityTransactionalCommand, Unit>, AddEntityHandler>();
        services.AddD3FragmentsEFCore<RetryTestDbContext>(
            [typeof(D3DbContext).Assembly],
            db => db
                .UseSqlite(_connection, sqlite =>
                {
                    if (retryOnFailure)
                    {
                        sqlite.ExecutionStrategy(x => new TestRetryingStrategy(x));
                    }
                })
                .AddInterceptors(_interceptor));
        var provider = services.BuildServiceProvider(validateScopes: true);

        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<RetryTestDbContext>().Database.EnsureCreated();
        return provider;
    }

    private static async Task ExecuteAsync<TRequest>(ServiceProvider provider, TRequest request)
        where TRequest : IRequest<Unit>
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IRequestExecutor<TRequest, Unit>>().ExecuteAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<int> CountAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<RetryTestDbContext>().Entities.CountAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task 再試行するstrategyでは_ITransactionalCommandを実行できる()
    {
        await using var provider = CreateServices(retryOnFailure: true);

        await ExecuteAsync(provider, new AddEntityTransactionalCommand());

        Assert.Equal(1, _recorder.HandlerCalls);
        Assert.Equal(0, _recorder.Compensations);
        Assert.Equal(1, await CountAsync(provider));
    }

    [Fact]
    public async Task 一時的な障害では_補償処理を呼び出してからHandlerを含むトランザクション全体をやり直す()
    {
        await using var provider = CreateServices(retryOnFailure: true);
        _interceptor.RemainingFailures = 1;

        await ExecuteAsync(provider, new AddEntityTransactionalCommand());

        Assert.Equal(2, _recorder.HandlerCalls);
        Assert.Equal(1, _recorder.Compensations);
        // 失敗した試行の変更は破棄され、1件だけ保存される
        Assert.Equal(1, await CountAsync(provider));
    }

    [Fact]
    public async Task ITransactionalCommandでないCommandは_Handlerをやり直さない()
    {
        await using var provider = CreateServices(retryOnFailure: true);
        _interceptor.RemainingFailures = 1;

        await ExecuteAsync(provider, new AddEntityCommand());

        // SaveChangesAsyncだけをEF Coreがやり直す
        Assert.Equal(1, _recorder.HandlerCalls);
        Assert.Equal(1, await CountAsync(provider));
    }

    [Fact]
    public async Task 再試行しないstrategyでは_一時的な障害でやり直さない()
    {
        await using var provider = CreateServices(retryOnFailure: false);
        _interceptor.RemainingFailures = 1;

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => ExecuteAsync(provider, new AddEntityTransactionalCommand()));

        Assert.IsType<TransientTestException>(exception.InnerException);

        Assert.Equal(1, _recorder.HandlerCalls);
        Assert.Equal(1, _recorder.Compensations);
        Assert.Equal(0, await CountAsync(provider));
    }

    [Fact]
    public async Task UnitOfWorkを置き換えた場合は_そのまま実行する()
    {
        var behavior = new ExecutionStrategyBehavior<AddEntityTransactionalCommand, Unit>(new NoopUnitOfWork());
        var calls = 0;

        var response = await behavior.HandleAsync(
            new AddEntityTransactionalCommand(),
            _ => { calls++; return Task.FromResult(Unit.Value); },
            TestContext.Current.CancellationToken);

        Assert.Equal(Unit.Value, response);
        Assert.Equal(1, calls);
        Assert.Equal(50, behavior.Order);
    }
}
