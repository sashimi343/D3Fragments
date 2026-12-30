using System.Linq.Expressions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace D3Fragments.EFCore.Tests;

internal sealed class Parcel(string name) : Entity
{
    public string Name { get; private set; } = name;
}

internal sealed class Shipment(string status) : AggregateRoot
{
    private readonly List<Parcel> _parcels = [];

    public string Status { get; private set; } = status;

    public IReadOnlyList<Parcel> Parcels => _parcels;

    public void ChangeStatus(string status) => Status = status;

    public void AddParcel(string name) => _parcels.Add(new Parcel(name));
}

internal sealed class ShipmentDbContext(DbContextOptions<ShipmentDbContext> options) : D3DbContext(options)
{
    public DbSet<Shipment> Shipments => Set<Shipment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Shipment>().HasMany(x => x.Parcels).WithOne().HasForeignKey("ShipmentId").IsRequired();
}

internal sealed class ShipmentRepository(ShipmentDbContext dbContext, Func<string, string>? addRowLock = null)
    : RepositoryBase<ShipmentDbContext, Shipment>(dbContext)
{
    protected override IQueryable<Shipment> AggregateQuery => Set.Include(x => x.Parcels);

    public Task<Shipment?> LockAsync(Expression<Func<Shipment, bool>> predicate) =>
        FindForUpdateAsync(predicate, TestContext.Current.CancellationToken);

    public string BaseAddRowLock(string selectSql) => base.AddRowLock(selectSql);

    protected override string AddRowLock(string selectSql) => addRowLock?.Invoke(selectSql) ?? base.AddRowLock(selectSql);
}

public sealed class FindForUpdateTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Shipment _shipment = new("packed");

    public FindForUpdateTests()
    {
        _connection.Open();
        using var dbContext = CreateContext();
        dbContext.Database.EnsureCreated();
        _shipment.AddParcel("a");
        _shipment.AddParcel("b");
        dbContext.Shipments.Add(_shipment);
        dbContext.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    private ShipmentDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<ShipmentDbContext>().UseSqlite(_connection).Options);

    [Fact]
    public async Task 条件に合う集約を子エンティティも含めて返す()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        dbContext.Shipments.Add(new Shipment("other"));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        dbContext.ChangeTracker.Clear();

        var found = await new ShipmentRepository(dbContext).LockAsync(x => x.Status == "packed");

        Assert.NotNull(found);
        Assert.Equal(_shipment.Id, found.Id);
        Assert.Equal(["a", "b"], found.Parcels.Select(x => x.Name).Order());
        Assert.Equal(EntityState.Unchanged, dbContext.Entry(found).State);
    }

    [Fact]
    public async Task 条件に合う集約がなければロックせずにnullを返す()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var lockedSql = new List<string>();
        var repository = new ShipmentRepository(dbContext, sql => { lockedSql.Add(sql); return sql; });

        Assert.Null(await repository.LockAsync(x => x.Status == "none"));
        Assert.Empty(lockedSql);
    }

    [Fact]
    public async Task 条件に合う集約が複数あればInvalidOperationExceptionを送出する()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        dbContext.Shipments.Add(new Shipment("packed"));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new ShipmentRepository(dbContext).LockAsync(x => x.Status == "packed"));
    }

    [Fact]
    public async Task 条件がnullの場合はArgumentNullExceptionを送出する()
    {
        await using var dbContext = CreateContext();

        await Assert.ThrowsAsync<ArgumentNullException>("predicate", () => new ShipmentRepository(dbContext).LockAsync(null!));
    }

    [Fact]
    public async Task トランザクションの外ではInvalidOperationExceptionを送出する()
    {
        await using var dbContext = CreateContext();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => new ShipmentRepository(dbContext).LockAsync(x => x.Id == _shipment.Id));

        Assert.Contains("ITransactionalCommand", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("packed")]
    [InlineData("changed")]
    public async Task 取得済みの集約は_未保存の変更の有無にかかわらず_ロックせずにInvalidOperationExceptionを送出する(string status)
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var lockedSql = new List<string>();
        var repository = new ShipmentRepository(dbContext, sql => { lockedSql.Add(sql); return sql; });
        var tracked = await repository.FindAsync(_shipment.Id, TestContext.Current.CancellationToken);
        tracked!.ChangeStatus(status);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.LockAsync(x => x.Id == _shipment.Id));

        Assert.Contains(nameof(Shipment), exception.Message, StringComparison.Ordinal);
        Assert.Contains(_shipment.Id.ToString(), exception.Message, StringComparison.Ordinal);
        Assert.Empty(lockedSql);
        Assert.Equal(status, tracked.Status);
    }

    [Fact]
    public async Task 同じ集約を2回ロックするとInvalidOperationExceptionを送出する()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = new ShipmentRepository(dbContext);
        Assert.NotNull(await repository.LockAsync(x => x.Id == _shipment.Id));

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.LockAsync(x => x.Id == _shipment.Id));
    }

    [Fact]
    public async Task 他の集約の未保存の変更は保存も破棄もしない()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var other = new Shipment("other");
        dbContext.Shipments.Add(other);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        other.ChangeStatus("changed");
        var repository = new ShipmentRepository(dbContext);

        Assert.NotNull(await repository.LockAsync(x => x.Id == _shipment.Id));

        Assert.Equal("changed", other.Status);
        Assert.Equal(EntityState.Modified, dbContext.Entry(other).State);
        Assert.False(await dbContext.Shipments.AnyAsync(x => x.Status == "changed", TestContext.Current.CancellationToken));
    }

    // IDを確定してからロックするまでの間に、別のトランザクションの変更が確定した状況を再現する
    private static ShipmentRepository CreateRepositoryChangedWhileWaiting(ShipmentDbContext dbContext, string changeSql) =>
        new(dbContext, sql =>
        {
            dbContext.Database.ExecuteSqlRaw(changeSql);
            return sql;
        });

    [Theory]
    [InlineData("UPDATE Shipments SET Status = 'sent'")]
    [InlineData("DELETE FROM Parcel; DELETE FROM Shipments")]
    public async Task ロックを待つ間に条件に合わなくなった場合はnullを返す(string changeSql)
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);

        Assert.Null(await CreateRepositoryChangedWhileWaiting(dbContext, changeSql).LockAsync(x => x.Status == "packed"));
    }

    // ロックを待つ間に行が削除され、同じIDの行が作り直されると、ロックは0件でも最後の取得では見つかる
    [Fact]
    public async Task ロックした行がなければ_条件に合う集約があってもnullを返す()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = new ShipmentRepository(dbContext, sql => sql + " AND 0");

        Assert.Null(await repository.LockAsync(x => x.Id == _shipment.Id));
        Assert.Empty(dbContext.ChangeTracker.Entries());
    }

    [Fact]
    public async Task AddRowLockはIDで検索するSELECT文を受け取り_返したSQLが波括弧も含めてそのまま実行される()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        string? selectSql = null;
        var repository = new ShipmentRepository(dbContext, sql =>
        {
            selectSql = sql;
            // SELECTの代わりに更新を実行し、SQLとパラメーターがそのまま使われることを確かめる
            return "UPDATE Shipments SET Status = '{0}' " + sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..].Replace("\"s\".", "", StringComparison.Ordinal) + " RETURNING Id";
        });

        var found = await repository.LockAsync(x => x.Id == _shipment.Id);

        Assert.StartsWith("SELECT \"s\".\"Id\"", selectSql, StringComparison.Ordinal);
        Assert.Equal("{0}", found!.Status);
    }

    [Fact]
    public async Task 対応していないプロバイダーではAddRowLockがNotSupportedExceptionを送出する()
    {
        await using var dbContext = new ShipmentDbContext(new DbContextOptionsBuilder<ShipmentDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

        var exception = Assert.Throws<NotSupportedException>(() => new ShipmentRepository(dbContext).BaseAddRowLock("SELECT 1"));

        Assert.Contains("Microsoft.EntityFrameworkCore.InMemory", exception.Message, StringComparison.Ordinal);
        Assert.Contains("SELECT 1", exception.Message, StringComparison.Ordinal);
    }
}

internal sealed class Depot(string name) : AggregateRoot
{
    public string Name { get; private set; } = name;

    public DepotOwner Owner { get; private set; } = new();
}

internal sealed class DepotOwner : Entity
{
    public bool IsActive { get; private set; } = true;
}

// 他のテーブルを参照するクエリフィルターを持つ集約
internal sealed class DepotDbContext(DbContextOptions<DepotDbContext> options) : D3DbContext(options)
{
    public DbSet<Depot> Depots => Set<Depot>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Depot>(builder =>
        {
            builder.HasOne(x => x.Owner).WithMany().IsRequired();
            builder.HasQueryFilter(x => x.Owner.IsActive);
        });
    }
}

internal sealed class DepotRepository(DepotDbContext dbContext, List<string> lockedSql, bool includesInactive = false) : RepositoryBase<DepotDbContext, Depot>(dbContext)
{
    protected override IQueryable<Depot> AggregateQuery => includesInactive ? Set.IgnoreQueryFilters() : Set;

    public Task<Depot?> LockAsync(UuidV7 id) => FindForUpdateAsync(x => x.Id == id, TestContext.Current.CancellationToken);

    protected override string AddRowLock(string selectSql)
    {
        lockedSql.Add(selectSql);
        return base.AddRowLock(selectSql);
    }
}

public sealed class FindForUpdateMappingTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly List<string> _lockedSql = [];

    public FindForUpdateMappingTests()
    {
        _connection.Open();
        using var dbContext = CreateContext();
        dbContext.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private DepotDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<DepotDbContext>().UseSqlite(_connection).Options);

    [Fact]
    public async Task クエリフィルターが参照するテーブルは_ロックのSQLに含めない()
    {
        var depot = new Depot("w");
        await using var dbContext = CreateContext();
        dbContext.Depots.Add(depot);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        dbContext.ChangeTracker.Clear();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = new DepotRepository(dbContext, _lockedSql);

        Assert.NotNull(await repository.LockAsync(depot.Id));
        Assert.DoesNotContain("JOIN", Assert.Single(_lockedSql), StringComparison.Ordinal);

        // 取得にはフィルターを適用し、対象外の集約は返さない
        await dbContext.Database.ExecuteSqlRawAsync("UPDATE DepotOwner SET IsActive = 0", TestContext.Current.CancellationToken);
        dbContext.ChangeTracker.Clear();
        Assert.Null(await repository.LockAsync(depot.Id));

        // AggregateQueryでフィルターを外したリポジトリでは、FindAsyncと同じく取得できる
        Assert.NotNull(await new DepotRepository(dbContext, _lockedSql, includesInactive: true).LockAsync(depot.Id));
    }
}

public class RowLockSqlTests
{
    [Fact]
    public void PostgreSQLでは文の末尾にFOR_UPDATEを付ける()
    {
        var sql = RowLockSql.Add("Npgsql.EntityFrameworkCore.PostgreSQL", "SELECT s.\"Id\" FROM \"Shipments\" AS s");

        Assert.Equal("SELECT s.\"Id\" FROM \"Shipments\" AS s" + Environment.NewLine + "FOR UPDATE", sql);
    }

    [Theory]
    [InlineData("[Shipments]")]
    [InlineData("[dbo].[Shipments]")]
    [InlineData("[My] AS [Shipments]")]
    public void SQL_Serverでは集約ルートのすべての列を取得し_そのテーブルだけにヒントを付ける(string table)
    {
        var sql = RowLockSql.Add("Microsoft.EntityFrameworkCore.SqlServer", $"SELECT [s].[Id]\r\nFROM {table} AS [s]\r\nWHERE EXISTS (\r\n    SELECT 1\r\nFROM [Parcel] AS [p])");

        Assert.Equal($"SELECT [s].*\r\nFROM {table} AS [s] WITH (UPDLOCK, ROWLOCK)\r\nWHERE EXISTS (\r\n    SELECT 1\r\nFROM [Parcel] AS [p])", sql);
    }

    [Fact]
    public void SQL_Serverでヒントを付ける位置が見つからなければ例外を送出する()
    {
        Assert.Throws<NotSupportedException>(() => RowLockSql.Add("Microsoft.EntityFrameworkCore.SqlServer", "SELECT [s].[Id]\r\nFROM (\r\n    SELECT 1 AS [Id]\r\n) AS [s]"));
    }

    [Fact]
    public void SQLiteではSQLを変えない()
    {
        Assert.Equal("SELECT 1", RowLockSql.Add("Microsoft.EntityFrameworkCore.Sqlite", "SELECT 1"));
    }
}
