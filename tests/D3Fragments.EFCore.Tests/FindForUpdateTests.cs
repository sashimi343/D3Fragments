using System.Linq.Expressions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace D3Fragments.EFCore.Tests;

internal sealed class ShipmentLabel(string text) : Entity
{
    public string Text { get; private set; } = text;
}

internal sealed class Parcel(string name) : Entity
{
    private readonly List<ShipmentLabel> _labels = [];
    private readonly List<Email> _contacts = [];

    public string Name { get; private set; } = name;

    public IReadOnlyList<ShipmentLabel> Labels => _labels;

    public IReadOnlyList<Email> Contacts => _contacts;

    public void AddContact(string email) => _contacts.Add(Email.Create(email));

    public void Rename(string name) => Name = name;

    public void AddLabel(string text) => _labels.Add(new ShipmentLabel(text));
}

internal sealed class Shipment(string status) : AggregateRoot
{
    private readonly List<Parcel> _parcels = [];
    private readonly List<Email> _contacts = [];

    public string Status { get; private set; } = status;

    public IReadOnlyList<Parcel> Parcels => _parcels;

    public IReadOnlyList<Email> Contacts => _contacts;

    public void AddContact(string email) => _contacts.Add(Email.Create(email));

    public void ReplaceContact(string email) => _contacts[0] = Email.Create(email);

    public void ChangeStatus(string status) => Status = status;

    public Parcel AddParcel(string name)
    {
        var parcel = new Parcel(name);
        _parcels.Add(parcel);
        return parcel;
    }

    public void RemoveParcel(Parcel parcel) => _parcels.Remove(parcel);

    public void AcceptParcel(Parcel parcel) => _parcels.Add(parcel);

    public void Raise(IDomainEvent domainEvent) => AddDomainEvent(domainEvent);
}

internal sealed class ShipmentDbContext(DbContextOptions<ShipmentDbContext> options) : D3DbContext(options)
{
    public DbSet<Shipment> Shipments => Set<Shipment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Shipment>().ComplexValueObjectCollection(x => x.Contacts);
        modelBuilder.Entity<Parcel>().ComplexValueObjectCollection(x => x.Contacts);
        modelBuilder.Entity<Shipment>().HasMany(x => x.Parcels).WithOne().HasForeignKey("ShipmentId").IsRequired();
        modelBuilder.Entity<Parcel>().HasMany(x => x.Labels).WithOne().HasForeignKey("ParcelId").IsRequired();
    }
}

internal sealed class ShipmentRepository(ShipmentDbContext dbContext, Func<string, string>? addRowLock = null)
    : RepositoryBase<ShipmentDbContext, Shipment>(dbContext)
{
    protected override IQueryable<Shipment> AggregateQuery => Set.Include(x => x.Parcels).ThenInclude(x => x.Labels);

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
        _shipment.AddParcel("a").AddLabel("a1");
        _shipment.AddParcel("b").AddLabel("b1");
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

    [Fact]
    public async Task 追跡中の集約は同じインスタンスを最新の値に更新し_ドメインイベントも残す()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = new ShipmentRepository(dbContext);
        var tracked = await repository.FindAsync(_shipment.Id, TestContext.Current.CancellationToken);
        var domainEvent = new TestDomainEvent(DateTimeOffset.UtcNow);
        tracked!.Raise(domainEvent);

        // 変更追跡を通さずに、別のトランザクションによる変更を再現する
        await dbContext.Database.ExecuteSqlRawAsync(
            """
            UPDATE Shipments SET Status = 'sent', Version = Version + 1;
            UPDATE Parcel SET Name = 'A' WHERE Name = 'a';
            DELETE FROM ShipmentLabel WHERE Text = 'b1';
            DELETE FROM Parcel WHERE Name = 'b';
            """,
            TestContext.Current.CancellationToken);
        await using (var other = CreateContext())
        {
            await other.Database.UseTransactionAsync(Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(transaction), TestContext.Current.CancellationToken);
            (await other.Shipments.SingleAsync(TestContext.Current.CancellationToken)).AddParcel("c");
            await other.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var found = await repository.LockAsync(x => x.Status == "sent");

        Assert.Same(tracked, found);
        Assert.Equal("sent", tracked.Status);
        Assert.Equal(["A", "c"], tracked.Parcels.Select(x => x.Name).Order());
        Assert.Equal(["a1"], tracked.Parcels.SelectMany(x => x.Labels).Select(x => x.Text));
        Assert.All(dbContext.ChangeTracker.Entries(), x => Assert.Equal(EntityState.Unchanged, x.State));
        Assert.Same(domainEvent, Assert.Single(((IHasDomainEvents)tracked).DomainEvents));

        // 最新のVersionを読んでいるため、変更を保存しても競合しない
        tracked.ChangeStatus("delivered");
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task 追跡中の集約の値オブジェクトのコレクションも最新にし_その後の変更を保存できる()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = new ShipmentRepository(dbContext);
        var tracked = (await repository.FindAsync(_shipment.Id, TestContext.Current.CancellationToken))!;
        var parcel = tracked.Parcels.Single(x => x.Name == "a");
        await using (var other = CreateContext())
        {
            await other.Database.UseTransactionAsync(Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(transaction), TestContext.Current.CancellationToken);
            var latest = await other.Shipments.Include(x => x.Parcels).SingleAsync(TestContext.Current.CancellationToken);
            latest.AddContact("root@example.com");
            latest.Parcels.Single(x => x.Name == "a").AddContact("child@example.com");
            await other.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var found = await repository.LockAsync(x => x.Id == _shipment.Id);

        Assert.Same(tracked, found);
        Assert.Equal(["root@example.com"], tracked.Contacts.Select(x => x.Value));
        Assert.Equal(["child@example.com"], parcel.Contacts.Select(x => x.Value));
        Assert.Equal(["a", "b"], tracked.Parcels.Select(x => x.Name).Order());
        Assert.Equal(5, dbContext.ChangeTracker.Entries().Count());
        Assert.All(dbContext.ChangeTracker.Entries(), x => Assert.Equal(EntityState.Unchanged, x.State));

        tracked.ReplaceContact("replaced@example.com");
        tracked.AddContact("added@example.com");
        parcel.AddContact("added@example.com");
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        dbContext.ChangeTracker.Clear();
        var saved = (await repository.FindAsync(_shipment.Id, TestContext.Current.CancellationToken))!;
        Assert.Equal(["replaced@example.com", "added@example.com"], saved.Contacts.Select(x => x.Value));
        Assert.Equal(["child@example.com", "added@example.com"], saved.Parcels.Single(x => x.Name == "a").Contacts.Select(x => x.Value));
    }

    private static readonly Dictionary<string, Action<Shipment, Shipment>> Changes = new()
    {
        ["集約ルートの変更"] = (shipment, _) => shipment.ChangeStatus("changed"),
        ["子の変更"] = (shipment, _) => shipment.Parcels[0].Rename("changed"),
        ["子の追加"] = (shipment, _) => shipment.AddParcel("added"),
        ["子の削除"] = (shipment, _) => shipment.RemoveParcel(shipment.Parcels[0]),
        ["孫の追加"] = (shipment, _) => shipment.Parcels[0].AddLabel("added"),
        ["別の集約への子の移動"] = (shipment, other) =>
        {
            var parcel = shipment.Parcels[0];
            shipment.RemoveParcel(parcel);
            other.AcceptParcel(parcel);
        },
    };

    public static TheoryData<string> ChangeNames => [.. Changes.Keys];

    [Theory]
    [MemberData(nameof(ChangeNames))]
    public async Task 追跡中の集約に未保存の変更があればInvalidOperationExceptionを送出する(string change)
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var other = new Shipment("other");
        dbContext.Shipments.Add(other);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        var lockedSql = new List<string>();
        var repository = new ShipmentRepository(dbContext, sql => { lockedSql.Add(sql); return sql; });
        var tracked = await repository.FindAsync(_shipment.Id, TestContext.Current.CancellationToken);
        Changes[change](tracked!, other);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.LockAsync(x => x.Id == _shipment.Id));

        Assert.Contains(nameof(Shipment), exception.Message, StringComparison.Ordinal);
        Assert.Contains(_shipment.Id.ToString(), exception.Message, StringComparison.Ordinal);
        Assert.Empty(lockedSql);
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
    [InlineData("DELETE FROM ShipmentLabel; DELETE FROM Parcel; DELETE FROM Shipments")]
    public async Task ロックを待つ間に条件に合わなくなった場合はnullを返す(string changeSql)
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);

        Assert.Null(await CreateRepositoryChangedWhileWaiting(dbContext, changeSql).LockAsync(x => x.Status == "packed"));
    }

    [Theory]
    [InlineData("UPDATE Shipments SET Status = 'sent'", 5)]
    [InlineData("DELETE FROM ShipmentLabel; DELETE FROM Parcel; DELETE FROM Shipments", 0)]
    public async Task 追跡中の集約がロックを待つ間に条件に合わなくなった場合もnullを返す(string changeSql, int expectedTrackedCount)
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = CreateRepositoryChangedWhileWaiting(dbContext, changeSql);
        await repository.FindAsync(_shipment.Id, TestContext.Current.CancellationToken);

        Assert.Null(await repository.LockAsync(x => x.Status == "packed"));
        Assert.Equal(expectedTrackedCount, dbContext.ChangeTracker.Entries().Count());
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
            return "UPDATE Shipments SET Status = '{0}' " + sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..].Replace("\"s\".", "", StringComparison.Ordinal);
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

    public List<DepotSlot> Slots { get; } = [];

    public List<DepotTag> Tags { get; } = [];

    public DepotOwner Owner { get; private set; } = new();
}

internal sealed class DepotSlot
{
    public string Code { get; set; } = "";
}

internal sealed class DepotTag : Entity
{
    public List<Depot> Depots { get; } = [];
}

internal sealed class DepotOwner : Entity
{
    public bool IsActive { get; private set; } = true;
}

// 読み直せないマッピング（JSON列の所有コレクション、多対多）と、他のテーブルを参照するクエリフィルターを持つ集約
internal sealed class DepotDbContext(DbContextOptions<DepotDbContext> options) : D3DbContext(options)
{
    public DbSet<Depot> Depots => Set<Depot>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Depot>(builder =>
        {
            builder.OwnsMany(x => x.Slots, x => x.ToJson());
            builder.HasMany(x => x.Tags).WithMany(x => x.Depots);
            builder.HasOne(x => x.Owner).WithMany().IsRequired();
            builder.HasQueryFilter(x => x.Owner.IsActive);
        });
    }
}

internal sealed class DepotRepository(DepotDbContext dbContext, List<string> lockedSql) : RepositoryBase<DepotDbContext, Depot>(dbContext)
{
    protected override IQueryable<Depot> AggregateQuery => Set.Include(x => x.Tags);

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

    private async Task<Depot> SeedAsync(Action<Depot> configure)
    {
        var depot = new Depot("w");
        configure(depot);
        await using var dbContext = CreateContext();
        dbContext.Depots.Add(depot);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return depot;
    }

    [Fact]
    public async Task クエリフィルターが参照するテーブルは_ロックのSQLに含めない()
    {
        var depot = await SeedAsync(_ => { });
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = new DepotRepository(dbContext, _lockedSql);

        Assert.NotNull(await repository.LockAsync(depot.Id));
        Assert.DoesNotContain("JOIN", Assert.Single(_lockedSql), StringComparison.Ordinal);

        // 取得にはフィルターを適用し、対象外の集約は返さない
        await dbContext.Database.ExecuteSqlRawAsync("UPDATE DepotOwner SET IsActive = 0", TestContext.Current.CancellationToken);
        Assert.Null(await repository.LockAsync(depot.Id));
    }

    [Fact]
    public async Task 追跡中の集約がJSON列の所有コレクションを含む場合は_ロックせずにNotSupportedExceptionを送出する()
    {
        var depot = await SeedAsync(x => x.Slots.Add(new DepotSlot { Code = "s" }));

        await AssertTrackedAggregateIsNotSupportedAsync(depot.Id, nameof(DepotSlot));
    }

    [Fact]
    public async Task 追跡中の集約が読み込み済みの多対多の関連を含む場合は_ロックせずにNotSupportedExceptionを送出する()
    {
        var depot = await SeedAsync(x => x.Tags.Add(new DepotTag()));

        await AssertTrackedAggregateIsNotSupportedAsync(depot.Id, nameof(Depot));
    }

    // 追跡中の場合だけ例外になり、追跡していなければ取得できることを確かめる
    private async Task AssertTrackedAggregateIsNotSupportedAsync(UuidV7 id, string expectedTypeName)
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = new DepotRepository(dbContext, _lockedSql);
        await repository.FindAsync(id, TestContext.Current.CancellationToken);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(() => repository.LockAsync(id));

        Assert.Contains(expectedTypeName, exception.Message, StringComparison.Ordinal);
        Assert.Empty(_lockedSql);
        dbContext.ChangeTracker.Clear();
        Assert.NotNull(await repository.LockAsync(id));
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
    public void SQL_Serverでは集約ルートのテーブルだけにヒントを付ける(string table)
    {
        var sql = RowLockSql.Add("Microsoft.EntityFrameworkCore.SqlServer", $"SELECT [s].[Id]\r\nFROM {table} AS [s]\r\nWHERE EXISTS (\r\n    SELECT 1\r\nFROM [Parcel] AS [p])");

        Assert.Equal($"SELECT [s].[Id]\r\nFROM {table} AS [s] WITH (UPDLOCK, ROWLOCK)\r\nWHERE EXISTS (\r\n    SELECT 1\r\nFROM [Parcel] AS [p])", sql);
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
