using System.Linq.Expressions;

using D3Fragments.EFCore;

using DotNet.Testcontainers.Containers;

using Microsoft.EntityFrameworkCore;

using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace D3Fragments.Testing.EFCore.Tests;

public sealed class TicketNote(string text) : Entity
{
    public string Text { get; private set; } = text;
}

public sealed class TicketVenue : Entity
{
    public bool IsOpen { get; private set; } = true;
}

public sealed class Ticket(string code) : AggregateRoot
{
    private readonly List<TicketNote> _notes = [];

    public string Code { get; private set; } = code;

    public int Count { get; private set; }

    public TicketVenue Venue { get; private set; } = new();

    public IReadOnlyList<TicketNote> Notes => _notes;

    public void Increment() => Count++;

    public void AddNote(string text) => _notes.Add(new TicketNote(text));
}

public sealed class TicketDbContext(DbContextOptions<TicketDbContext> options) : D3DbContext(options)
{
    public DbSet<Ticket> Tickets => Set<Ticket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Ticket>().HasMany(x => x.Notes).WithOne().HasForeignKey("TicketId").IsRequired();
        // SQL Serverで主キーを非クラスター化インデックスにしても、行の本体までロックすることを確かめるために使う
        modelBuilder.Entity<Ticket>().HasKey(x => x.Id).IsClustered(false);
        modelBuilder.Entity<Ticket>().HasIndex(x => x.Code).IsUnique().IsClustered();
        // SQL Serverで、IDとVersionだけを読むSELECTが行の本体を読まずに済むインデックスがあっても、行の本体までロックすることを確かめるために使う
        SqlServerIndexBuilderExtensions.IncludeProperties(modelBuilder.Entity<Ticket>().HasIndex(x => x.Id), x => x.Version);
        // 取得のSQLはTicketVenueとJOINされるが、ロックするのはTicketの行だけであることを確かめるために使う
        modelBuilder.Entity<Ticket>().HasOne(x => x.Venue).WithMany().IsRequired();
        modelBuilder.Entity<Ticket>().HasQueryFilter(x => x.Venue.IsOpen);
    }
}

public sealed class TicketRepository(TicketDbContext dbContext) : RepositoryBase<TicketDbContext, Ticket>(dbContext)
{
    protected override IQueryable<Ticket> AggregateQuery => Set.Include(x => x.Notes);

    public Task<Ticket?> LockAsync(Expression<Func<Ticket, bool>> predicate, CancellationToken cancellationToken) =>
        FindForUpdateAsync(predicate, cancellationToken);
}

public sealed class PostgreSqlTicketFixture : DatabaseContainerFixture<TicketDbContext>
{
    protected override IDatabaseContainer CreateContainer() => new PostgreSqlBuilder("postgres:18-alpine").Build();

    public override TicketDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<TicketDbContext>().UseNpgsql(ConnectionString).Options);
}

public sealed class SqlServerTicketFixture : DatabaseContainerFixture<TicketDbContext>
{
    protected override IDatabaseContainer CreateContainer() => new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public override TicketDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<TicketDbContext>().UseSqlServer(ConnectionString).Options);
}

public sealed class PostgreSqlFindForUpdateTests(PostgreSqlTicketFixture fixture)
    : FindForUpdateDatabaseTests<PostgreSqlTicketFixture>(fixture), IClassFixture<PostgreSqlTicketFixture>
{
    protected override string LockTimeoutSql => "SET lock_timeout = '500ms'";

    protected override string BlockedSessionCountSql => """SELECT count(*)::int AS "Value" FROM pg_stat_activity WHERE wait_event_type = 'Lock'""";
}

public sealed class SqlServerFindForUpdateTests(SqlServerTicketFixture fixture)
    : FindForUpdateDatabaseTests<SqlServerTicketFixture>(fixture), IClassFixture<SqlServerTicketFixture>
{
    protected override string LockTimeoutSql => "SET LOCK_TIMEOUT 500";

    protected override string BlockedSessionCountSql => "SELECT COUNT(*) AS [Value] FROM sys.dm_exec_requests WHERE blocking_session_id <> 0";
}

// FindForUpdateAsync の行ロックを、実際のデータベースで複数の接続を使って確かめる
public abstract class FindForUpdateDatabaseTests<TFixture>(TFixture fixture)
    where TFixture : DatabaseContainerFixture<TicketDbContext>
{
    protected abstract string LockTimeoutSql { get; }

    protected abstract string BlockedSessionCountSql { get; }

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    private async Task<Ticket> SeedAsync()
    {
        var ticket = new Ticket(TestData.Unique("ticket"));
        ticket.AddNote("first");
        await using var dbContext = fixture.CreateDbContext();
        dbContext.Tickets.Add(ticket);
        await dbContext.SaveChangesAsync(CancellationToken);
        return ticket;
    }

    // ロックを500msまで待って更新し、待ちきれなければfalseを返す
    private async Task<bool> TryUpdateAsync(Func<TicketDbContext, Task<int>> update)
    {
        await using var dbContext = fixture.CreateDbContext();
        await dbContext.Database.OpenConnectionAsync(CancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync(LockTimeoutSql, CancellationToken);
        try
        {
            Assert.Equal(1, await update(dbContext));
            return true;
        }
        catch (Exception exception) when (IsLockTimeout(exception) || IsLockTimeout(exception.InnerException))
        {
            return false;
        }
    }

    // 別のセッションがロックを待ち始めるまで待つ。待ち始めなければ、10秒でキャンセルして失敗させる
    private async Task WaitUntilBlockedAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await using var dbContext = fixture.CreateDbContext();
        while (await dbContext.Database.SqlQueryRaw<int>(BlockedSessionCountSql).SingleAsync(timeout.Token) == 0)
        {
        }
    }

    private static bool IsLockTimeout(Exception? exception) => exception is
        Npgsql.PostgresException { SqlState: "55P03" } or Microsoft.Data.SqlClient.SqlException { Number: 1222 };

    [Fact]
    public async Task 集約ルートの行だけをトランザクションが終わるまでロックする()
    {
        var ticket = await SeedAsync();
        var other = await SeedAsync();
        await using var dbContext = fixture.CreateDbContext();
        Task<bool> TryUpdateTicketAsync(Ticket target) =>
            TryUpdateAsync(x => x.Tickets.Where(t => t.Code == target.Code).ExecuteUpdateAsync(s => s.SetProperty(t => t.Count, 9), CancellationToken));

        await using (var transaction = await dbContext.Database.BeginTransactionAsync(CancellationToken))
        {
            // 条件で子テーブルを参照しても、子の行はロックしない
            var locked = await new TicketRepository(dbContext).LockAsync(x => x.Code == ticket.Code && x.Notes.Any(n => n.Text == "first"), CancellationToken);

            Assert.Equal(ticket.Id, locked!.Id);
            Assert.Single(locked.Notes);
            Assert.False(await TryUpdateTicketAsync(ticket));
            Assert.True(await TryUpdateTicketAsync(other));
            var noteId = ticket.Notes[0].Id;
            Assert.True(await TryUpdateAsync(x => x.Set<TicketNote>().Where(n => n.Id == noteId).ExecuteUpdateAsync(s => s.SetProperty(n => n.Text, "changed"), CancellationToken)));
            var venueId = ticket.Venue.Id;
            Assert.True(await TryUpdateAsync(x => x.Set<TicketVenue>().Where(v => v.Id == venueId).ExecuteUpdateAsync(s => s.SetProperty(v => v.Version, 5), CancellationToken)));
            await transaction.CommitAsync(CancellationToken);
        }

        Assert.True(await TryUpdateTicketAsync(ticket));
    }

    [Fact]
    public async Task ロックを待った後は_先に確定した最新の状態を返す()
    {
        var id = (await SeedAsync()).Id;
        await using var first = fixture.CreateDbContext();
        await using var second = fixture.CreateDbContext();
        await using var secondTransaction = await second.Database.BeginTransactionAsync(CancellationToken);
        var secondRepository = new TicketRepository(second);

        Task<Ticket?> waiting;
        await using (var firstTransaction = await first.Database.BeginTransactionAsync(CancellationToken))
        {
            var locked = await new TicketRepository(first).LockAsync(x => x.Id == id, CancellationToken);
            waiting = secondRepository.LockAsync(x => x.Id == id, CancellationToken);
            await WaitUntilBlockedAsync();
            Assert.False(waiting.IsCompleted);

            locked!.Increment();
            locked.AddNote("second");
            await first.SaveChangesAsync(CancellationToken);
            await firstTransaction.CommitAsync(CancellationToken);
        }

        var found = await waiting;
        Assert.Equal(1, found!.Count);
        Assert.Equal(["first", "second"], found.Notes.Select(x => x.Text).Order());

        // 楽観ロックの競合も起きない
        found.Increment();
        await second.SaveChangesAsync(CancellationToken);
        await secondTransaction.CommitAsync(CancellationToken);
    }
}
