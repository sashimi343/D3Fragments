using D3Fragments.Analyzers.Tests.Helpers;
using Verifier = D3Fragments.Analyzers.Tests.Helpers.AnalyzerVerifier<D3Fragments.Analyzers.Rules.PersistenceApiAnalyzer>;

namespace D3Fragments.Analyzers.Tests.Rules;

public sealed class PersistenceApiAnalyzerTests
{
    private const ArchitectureLayerType All =
        ArchitectureLayerType.Presentation | ArchitectureLayerType.Application | ArchitectureLayerType.Domain | ArchitectureLayerType.Infrastructure;

    // 各モジュールレイヤーの型。テストごとに参照元の型を追加する
    private const string Types = """
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using D3Fragments;
        using D3Fragments.Application;
        using D3Fragments.EFCore;
        using Microsoft.EntityFrameworkCore;

        public sealed class Shelf : AggregateRoot
        {
            public void Update() { }
        }
        public sealed class AuditLog
        {
            public int Id { get; set; }
        }
        public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
        {
            public DbSet<Shelf> Shelves => Set<Shelf>();
            public DbSet<AuditLog> Logs => Set<AuditLog>();
        }
        public interface IShelfRepository : IRepository<Shelf> { }
        public sealed record AddShelf : ICommand<int>;
        """;

    private static Microsoft.CodeAnalysis.Testing.DiagnosticResult Expect(Microsoft.CodeAnalysis.DiagnosticDescriptor descriptor, int location, params object[] arguments) =>
        Verifier.Diagnostic(descriptor).WithLocation(location).WithArguments(arguments);

    [Fact]
    public async Task HandlerSavingThroughUnitOfWork_ReportsDfr0012()
    {
        const string source = Types + """
            public sealed class AddShelfHandler(IUnitOfWork unitOfWork) : IRequestHandler<AddShelf, int>
            {
                public async Task<int> HandleAsync(AddShelf request, CancellationToken cancellationToken)
                {
                    await {|#0:unitOfWork.SaveChangesAsync(cancellationToken)|};
                    return 0;
                }
            }
            """;

        await Verifier.VerifyAsync(source, All, Expect(DiagnosticDescriptors.DFR0012, 0, "AddShelfHandler", "IUnitOfWork.SaveChangesAsync"));
    }

    [Fact]
    public async Task RepositorySavingOrControllingTransactions_ReportsDfr0012()
    {
        const string source = Types + """
            public sealed class ShelfRepository(AppDbContext dbContext) : RepositoryBase<AppDbContext, Shelf>(dbContext), IShelfRepository
            {
                public async Task SaveAsync(CancellationToken cancellationToken)
                {
                    await using var transaction = await {|#0:dbContext.Database.BeginTransactionAsync(cancellationToken)|};
                    await {|#1:dbContext.SaveChangesAsync(cancellationToken)|};
                    await {|#2:transaction.CommitAsync(cancellationToken)|};
                }
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0012, 0, "ShelfRepository", "DatabaseFacade.BeginTransactionAsync"),
            Expect(DiagnosticDescriptors.DFR0012, 1, "ShelfRepository", "DbContext.SaveChangesAsync"),
            Expect(DiagnosticDescriptors.DFR0012, 2, "ShelfRepository", "IDbContextTransaction.CommitAsync"));
    }

    [Fact]
    public async Task PipelineBehaviorDbContextAndUnitOfWork_MayControlPersistence()
    {
        const string source = Types + """
            public sealed class AuditBehavior<TRequest, TResponse>(IUnitOfWork unitOfWork) : IPipelineBehavior<TRequest, TResponse>
                where TRequest : IRequest<TResponse>
            {
                public int Order => 400;

                public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
                {
                    var response = await next(cancellationToken);
                    await unitOfWork.SaveChangesAsync(cancellationToken);
                    return response;
                }
            }
            public sealed class AuditedDbContext(DbContextOptions<AuditedDbContext> options) : DbContext(options)
            {
                public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) =>
                    base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            }
            public sealed class CustomUnitOfWork(AppDbContext dbContext) : IUnitOfWork
            {
                public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => dbContext.SaveChangesAsync(cancellationToken);

                public void DiscardChanges() => dbContext.ChangeTracker.Clear();

                public async Task<TResponse> ExecuteInTransactionAsync<TResponse>(System.Func<CancellationToken, Task<TResponse>> action, CancellationToken cancellationToken)
                {
                    await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
                    var response = await action(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return response;
                }
            }
            """;

        await Verifier.VerifyAsync(source, All);
    }

    [Fact]
    public async Task UpdateOrAttachForEntity_ReportsDfr0013()
    {
        const string source = Types + """
            public sealed class ShelfRepository(AppDbContext dbContext) : RepositoryBase<AppDbContext, Shelf>(dbContext), IShelfRepository
            {
                public void Store(Shelf shelf, List<Shelf> shelves)
                {
                    {|#0:dbContext.Update(shelf)|};
                    {|#1:dbContext.Shelves.Update(shelf)|};
                    {|#2:dbContext.Attach(shelf)|};
                    {|#3:dbContext.Shelves.AttachRange(shelves)|};
                    {|#4:dbContext.UpdateRange(shelf, shelf)|};
                }
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0013, 0, "DbContext.Update", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0013, 1, "DbSet.Update", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0013, 2, "DbContext.Attach", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0013, 3, "DbSet.AttachRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0013, 4, "DbContext.UpdateRange", "Shelf"));
    }

    [Fact]
    public async Task UpdateOrAttachForEnumerableOfEntities_ReportsDfr0013()
    {
        const string source = Types + """
            public sealed class Book : Entity { }

            public sealed class Importer(AppDbContext dbContext)
            {
                public void Import(Shelf shelf, IEnumerable<Shelf> shelves, IEnumerable<Book> books, AuditLog log, IEnumerable<AuditLog> logs)
                {
                    {|#0:dbContext.UpdateRange(shelves)|};
                    {|#1:dbContext.AttachRange(shelves.Where(x => x.Version > 1))|};
                    {|#2:dbContext.UpdateRange([shelf])|};
                    {|#3:dbContext.AttachRange([log, .. shelves])|};
                    {|#4:dbContext.UpdateRange(books)|};
                    dbContext.UpdateRange(logs);
                    dbContext.AttachRange([log, .. logs]);
                }
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0013, 0, "DbContext.UpdateRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0013, 1, "DbContext.AttachRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0013, 2, "DbContext.UpdateRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0013, 3, "DbContext.AttachRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0013, 4, "DbContext.UpdateRange", "Book"));
    }

    [Fact]
    public async Task UpdateOrAttachForTypeParameterConstrainedToEntity_ReportsDfr0013()
    {
        const string source = Types + """
            public abstract class AppRepository<T>(AppDbContext dbContext) : RepositoryBase<AppDbContext, T>(dbContext) where T : AggregateRoot
            {
                public void Save(T value, IEnumerable<T> values)
                {
                    {|#0:Set.Update(value)|};
                    {|#1:Set.AttachRange(values)|};
                    {|#2:DbContext.Attach(value)|};
                    {|#3:DbContext.UpdateRange(values)|};
                }

                public void SaveDerived<TDerived>(TDerived value) where TDerived : T => {|#4:DbContext.Update(value)|};
                public void SaveChild<TChild>(TChild value) where TChild : Entity => {|#5:DbContext.Attach(value)|};
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0013, 0, "DbSet.Update", "T"),
            Expect(DiagnosticDescriptors.DFR0013, 1, "DbSet.AttachRange", "T"),
            Expect(DiagnosticDescriptors.DFR0013, 2, "DbContext.Attach", "T"),
            Expect(DiagnosticDescriptors.DFR0013, 3, "DbContext.UpdateRange", "T"),
            Expect(DiagnosticDescriptors.DFR0013, 4, "DbContext.Update", "TDerived"),
            Expect(DiagnosticDescriptors.DFR0013, 5, "DbContext.Attach", "TChild"));
    }

    // 自身を要素とするコレクションに制約された型引数でも、判定が無限に再帰しない
    [Fact]
    public async Task UpdateOrAttachForTypeParameterNotConstrainedToEntity_ReportsNothing()
    {
        const string source = Types + """
            public class LogBase { }

            public sealed class Importer(AppDbContext dbContext)
            {
                public void Unconstrained<T>(T value) where T : class => dbContext.Update(value);
                public void NonEntity<T>(T value) where T : LogBase => dbContext.Attach(value);
                public void Recursive<T>(T value) where T : class, IEnumerable<T> => dbContext.Update(value);
            }
            """;

        await Verifier.VerifyAsync(source, All);
    }

    // エンティティ以外の型（キーをDB側で採番するテーブル等）と、同名のドメインメソッドは対象外
    [Fact]
    public async Task UpdateForNonEntityOrDomainMethod_ReportsNothing()
    {
        const string source = Types + """
            public sealed class AuditWriter(AppDbContext dbContext)
            {
                public void Write(AuditLog log, Shelf shelf)
                {
                    dbContext.Update(log);
                    dbContext.Logs.Update(log);
                    shelf.Update();
                }
            }
            """;

        await Verifier.VerifyAsync(source, All);
    }

    [Fact]
    public async Task RemovingAggregateWithoutToken_ReportsDfr0021()
    {
        const string source = Types + """
            public sealed class ShelfRepository(AppDbContext dbContext) : RepositoryBase<AppDbContext, Shelf>(dbContext), IShelfRepository
            {
                public void DeleteAll(Shelf shelf, List<Shelf> shelves, DeletionToken<Shelf> token, List<DeletionToken<Shelf>> tokens)
                {
                    {|#0:Set.Remove(shelf)|};
                    {|#1:DbContext.Remove(shelf)|};
                    {|#2:DbContext.Remove<Shelf>(shelf)|};
                    {|#3:Set.RemoveRange(shelves)|};
                    {|#4:DbContext.RemoveRange(shelves)|};
                    {|#5:DbContext.RemoveRange(shelf, shelf)|};
                    {|#6:Set.RemoveRange(tokens.Select(x => x.Entity))|};
                    {|#7:Set.RemoveRange(token.Entity)|};
                    var entity = token.Entity;
                    {|#8:Set.Remove(entity)|};
                }
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0021, 0, "DbSet.Remove", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 1, "DbContext.Remove", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 2, "DbContext.Remove", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 3, "DbSet.RemoveRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 4, "DbContext.RemoveRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 5, "DbContext.RemoveRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 6, "DbSet.RemoveRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 7, "DbSet.RemoveRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 8, "DbSet.Remove", "Shelf"));
    }

    // DeletionToken 以外の型の Entity プロパティは、削除ルールを通った証明にならない
    [Fact]
    public async Task NonRepositoryRemovingAggregateOrEntityOfOtherType_ReportsDfr0021()
    {
        const string source = Types + """
            public sealed record Holder(Shelf Entity);
            public sealed class ShelfCleaner(AppDbContext dbContext)
            {
                public void Clean(Shelf shelf, Holder holder)
                {
                    {|#0:dbContext.Shelves.Remove(shelf)|};
                    {|#1:dbContext.Remove(holder.Entity)|};
                }
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0021, 0, "DbSet.Remove", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 1, "DbContext.Remove", "Shelf"));
    }

    [Fact]
    public async Task RemovingEnumerableOfAggregates_ReportsDfr0021()
    {
        const string source = Types + """
            public sealed class ShelfCleaner(AppDbContext dbContext)
            {
                public void Clean(IEnumerable<Shelf> shelves)
                {
                    {|#0:dbContext.RemoveRange(shelves)|};
                    {|#1:dbContext.RemoveRange(shelves.Where(x => x.Version > 1))|};
                }

                public void CleanCollectionExpressions(Shelf shelf, IEnumerable<Shelf> shelves, AuditLog log)
                {
                    {|#2:dbContext.RemoveRange([shelf, shelf])|};
                    {|#3:dbContext.RemoveRange([.. shelves])|};
                    {|#4:dbContext.RemoveRange([log, .. shelves])|};
                    dbContext.RemoveRange([log]);
                }
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0021, 0, "DbContext.RemoveRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 1, "DbContext.RemoveRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 2, "DbContext.RemoveRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 3, "DbContext.RemoveRange", "Shelf"),
            Expect(DiagnosticDescriptors.DFR0021, 4, "DbContext.RemoveRange", "Shelf"));
    }

    // 自身を要素とするコレクションに制約された型引数でも、判定が無限に再帰しない
    [Fact]
    public async Task RemovingTypeParameterWithRecursiveConstraint_ReportsNothing()
    {
        const string source = Types + """
            public sealed class Cleaner(AppDbContext dbContext)
            {
                public void Clean<T>(T value) where T : class, IEnumerable<T> => dbContext.Remove(value);
            }
            """;

        await Verifier.VerifyAsync(source, All);
    }

    // 共通の基底リポジトリのように、対象の型が型引数の場合は制約で判定する
    [Fact]
    public async Task RemovingTypeParameterConstrainedToAggregate_ReportsDfr0021()
    {
        const string source = Types + """
            public abstract class AppRepository<T>(AppDbContext dbContext) : RepositoryBase<AppDbContext, T>(dbContext) where T : AggregateRoot
            {
                public void DeleteAll(T aggregate, IEnumerable<T> aggregates, DeletionToken<T> token)
                {
                    {|#0:Set.Remove(aggregate)|};
                    {|#1:Set.RemoveRange(aggregates)|};
                    {|#2:DbContext.Remove(aggregate)|};
                    {|#3:DbContext.RemoveRange(aggregates)|};
                    Set.Remove(token.Entity);
                }

                public void DeleteDerived<TDerived>(TDerived aggregate) where TDerived : T => {|#4:DbContext.Remove(aggregate)|};

                public void DeleteOther<TOther>(TOther other) where TOther : class => DbContext.Remove(other);
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0021, 0, "DbSet.Remove", "T"),
            Expect(DiagnosticDescriptors.DFR0021, 1, "DbSet.RemoveRange", "T"),
            Expect(DiagnosticDescriptors.DFR0021, 2, "DbContext.Remove", "T"),
            Expect(DiagnosticDescriptors.DFR0021, 3, "DbContext.RemoveRange", "T"),
            Expect(DiagnosticDescriptors.DFR0021, 4, "DbContext.Remove", "TDerived"));
    }

    [Fact]
    public async Task RemovingTokenEntityOrNonAggregate_ReportsNothing()
    {
        const string source = Types + """
            public sealed class Book : Entity { }
            public sealed class ShelfRepository(AppDbContext dbContext) : RepositoryBase<AppDbContext, Shelf>(dbContext), IShelfRepository
            {
                public override void Delete(DeletionToken<Shelf> token)
                {
                    Set.Remove(token.Entity);
                    DbContext.Remove(token.Entity);
                    DbContext.Remove((object)token.Entity);
                    base.Delete(token);
                }

                public void DeleteOthers(Book book, AuditLog log, List<AuditLog> logs, List<Shelf> shelves, Shelf shelf)
                {
                    DbContext.Remove(book);
                    DbContext.Remove(log);
                    DbContext.Logs.RemoveRange(logs);
                    shelves.Remove(shelf);
                }
            }
            """;

        await Verifier.VerifyAsync(source, All);
    }

    [Fact]
    public async Task RepositoryDisablingTracking_ReportsDfr0014()
    {
        const string source = Types + """
            public sealed class ShelfRepository(AppDbContext dbContext) : RepositoryBase<AppDbContext, Shelf>(dbContext), IShelfRepository
            {
                public Task<List<Shelf>> ListAsync(CancellationToken cancellationToken) =>
                    {|#0:Set.AsNoTracking()|}.ToListAsync(cancellationToken);

                public Task<List<Shelf>> ListIdentityResolvedAsync(CancellationToken cancellationToken) =>
                    {|#1:Set.AsTracking(QueryTrackingBehavior.NoTrackingWithIdentityResolution)|}.ToListAsync(cancellationToken);

                public Task<List<Shelf>> ListTrackedAsync(CancellationToken cancellationToken) =>
                    Set.AsTracking().AsTracking(QueryTrackingBehavior.TrackAll).ToListAsync(cancellationToken);
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0014, 0, "ShelfRepository", "AsNoTracking"),
            Expect(DiagnosticDescriptors.DFR0014, 1, "ShelfRepository", "AsTracking"));
    }

    [Fact]
    public async Task QueryServiceDisablingTracking_ReportsNothing()
    {
        const string source = Types + """
            public sealed class ShelfQueryService(AppDbContext dbContext)
            {
                public Task<int> CountAsync(CancellationToken cancellationToken) => dbContext.Shelves.AsNoTracking().CountAsync(cancellationToken);
            }
            """;

        await Verifier.VerifyAsync(source, All);
    }

    [Fact]
    public async Task RepositoryExecutingImmediateOperationDirectly_ReportsDfr0020()
    {
        const string source = Types + """
            public sealed class ShelfRepository(AppDbContext dbContext) : RepositoryBase<AppDbContext, Shelf>(dbContext), IShelfRepository
            {
                public void Run()
                {
                    {|#0:Set.ExecuteDelete()|};
                    {|#1:Set.ExecuteUpdate(s => s.SetProperty(x => x.Version, 1))|};
                    {|#2:DbContext.Database.ExecuteSqlRaw("DELETE FROM Logs")|};
                    {|#3:DbContext.Database.ExecuteSql($"DELETE FROM Logs")|};
                }

                public async Task RunAsync(CancellationToken cancellationToken)
                {
                    await {|#4:Set.ExecuteDeleteAsync(cancellationToken)|};
                    await {|#5:Set.ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, 1), cancellationToken)|};
                    await {|#6:DbContext.Database.ExecuteSqlAsync($"DELETE FROM Logs", cancellationToken)|};
                    await {|#7:DbContext.Database.ExecuteSqlRawAsync("DELETE FROM Logs", cancellationToken)|};
                    await {|#8:DbContext.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM Logs", cancellationToken)|};
                    await ExecuteImmediateAsync(ct => Task.Run(() => {|#9:Set.ExecuteDelete()|}, ct), cancellationToken);
                    System.Func<CancellationToken, Task<int>> operation = ct => {|#10:Set.ExecuteDeleteAsync(ct)|};
                    await ExecuteImmediateAsync(operation, cancellationToken);
                }
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0020, 0, "ShelfRepository", "ExecuteDelete"),
            Expect(DiagnosticDescriptors.DFR0020, 1, "ShelfRepository", "ExecuteUpdate"),
            Expect(DiagnosticDescriptors.DFR0020, 2, "ShelfRepository", "ExecuteSqlRaw"),
            Expect(DiagnosticDescriptors.DFR0020, 3, "ShelfRepository", "ExecuteSql"),
            Expect(DiagnosticDescriptors.DFR0020, 4, "ShelfRepository", "ExecuteDeleteAsync"),
            Expect(DiagnosticDescriptors.DFR0020, 5, "ShelfRepository", "ExecuteUpdateAsync"),
            Expect(DiagnosticDescriptors.DFR0020, 6, "ShelfRepository", "ExecuteSqlAsync"),
            Expect(DiagnosticDescriptors.DFR0020, 7, "ShelfRepository", "ExecuteSqlRawAsync"),
            Expect(DiagnosticDescriptors.DFR0020, 8, "ShelfRepository", "ExecuteSqlInterpolatedAsync"),
            Expect(DiagnosticDescriptors.DFR0020, 10, "ShelfRepository", "ExecuteDeleteAsync"));
    }

    [Fact]
    public async Task RepositoryGettingDbConnectionDirectly_ReportsDfr0020()
    {
        const string source = Types + """
            public sealed class ShelfRepository(AppDbContext dbContext) : RepositoryBase<AppDbContext, Shelf>(dbContext), IShelfRepository
            {
                public async Task RunAsync(CancellationToken cancellationToken)
                {
                    await using var command = {|#0:DbContext.Database.GetDbConnection()|}.CreateCommand();
                    await using var other = {|#1:RelationalDatabaseFacadeExtensions.GetDbConnection(DbContext.Database)|}.CreateCommand();
                }
            }
            """;

        await Verifier.VerifyAsync(source, All,
            Expect(DiagnosticDescriptors.DFR0020, 0, "ShelfRepository", "GetDbConnection"),
            Expect(DiagnosticDescriptors.DFR0020, 1, "ShelfRepository", "GetDbConnection"));
    }

    [Fact]
    public async Task RepositoryGettingDbConnectionInsideExecuteImmediate_ReportsNothing()
    {
        const string source = Types + """
            public sealed class ShelfRepository(AppDbContext dbContext) : RepositoryBase<AppDbContext, Shelf>(dbContext), IShelfRepository
            {
                public Task<int> RunAsync(CancellationToken cancellationToken) =>
                    ExecuteImmediateAsync(async ct =>
                    {
                        await using var command = DbContext.Database.GetDbConnection().CreateCommand();
                        return await command.ExecuteNonQueryAsync(ct);
                    }, cancellationToken);
            }
            """;

        await Verifier.VerifyAsync(source, All);
    }

    [Fact]
    public async Task QueryServiceGettingDbConnection_ReportsNothing()
    {
        const string source = Types + """
            public sealed class ShelfQueryService(AppDbContext dbContext)
            {
                public string GetDatabaseName() => dbContext.Database.GetDbConnection().Database;
            }
            """;

        await Verifier.VerifyAsync(source, All);
    }

    [Fact]
    public async Task RepositoryExecutingImmediateOperationInsideExecuteImmediate_ReportsNothing()
    {
        const string source = Types + """
            public sealed class ShelfRepository(AppDbContext dbContext) : RepositoryBase<AppDbContext, Shelf>(dbContext), IShelfRepository
            {
                public async Task RunAsync(CancellationToken cancellationToken)
                {
                    await ExecuteImmediateAsync(ct => Set.ExecuteDeleteAsync(ct), cancellationToken);
                    await ExecuteImmediateAsync(ct => Set.ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, 1), ct), cancellationToken);
                    await ExecuteImmediateAsync(ct => DbContext.Database.ExecuteSqlAsync($"DELETE FROM Logs", ct), cancellationToken);
                    await ExecuteImmediateAsync(async ct =>
                    {
                        var deleted = await Set.ExecuteDeleteAsync(ct);
                        return deleted + await DbContext.Database.ExecuteSqlRawAsync("DELETE FROM Logs", ct);
                    }, cancellationToken);
                }
            }
            """;

        await Verifier.VerifyAsync(source, All);
    }

    [Fact]
    public async Task NonRepositoryExecutingImmediateOperation_ReportsNothing()
    {
        const string source = Types + """
            public sealed class LogCleaner(AppDbContext dbContext)
            {
                public Task<int> CleanAsync(CancellationToken cancellationToken) => dbContext.Logs.ExecuteDeleteAsync(cancellationToken);
            }
            """;

        await Verifier.VerifyAsync(source, All);
    }

    [Fact]
    public async Task AssemblyWithoutAttribute_ReportsNothing()
    {
        const string source = Types + """
            public sealed class Seeder(AppDbContext dbContext)
            {
                public Task SeedAsync(Shelf shelf)
                {
                    dbContext.Update(shelf);
                    dbContext.Remove(shelf);
                    return dbContext.SaveChangesAsync();
                }
            }
            """;

        await Verifier.VerifyAsync(source);
    }
}
