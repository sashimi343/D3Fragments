using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace D3Fragments.EFCore.Tests;

internal sealed class Shelf : Entity
{
    public int Capacity { get; private set; }

    public void ChangeCapacity(int capacity) => Capacity = capacity;
}

internal sealed class Warehouse(string region, string code) : AggregateRoot
{
    private readonly List<Shelf> _shelves = [];

    public string Region { get; private set; } = region;

    public string Code { get; private set; } = code;

    public IReadOnlyList<Shelf> Shelves => _shelves;

    public void AddShelf() => _shelves.Add(new Shelf());
}

// 子エンティティが複合キー（代替キー）で集約ルートを参照する集約
internal sealed class WarehouseDbContext(DbContextOptions<WarehouseDbContext> options) : D3DbContext(options)
{
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Warehouse>().HasMany(x => x.Shelves).WithOne()
            .HasForeignKey("WarehouseRegion", "WarehouseCode")
            .HasPrincipalKey(x => new { x.Region, x.Code })
            .IsRequired();
}

public sealed class CompositeKeyAggregateTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public CompositeKeyAggregateTests()
    {
        _connection.Open();
        using var dbContext = CreateContext();
        dbContext.Database.EnsureCreated();
        // キーの一部だけが同じ集約や、値の並びだけが違う集約を取り違えないことを確かめる
        foreach (var (region, code) in new[] { ("a", "a"), ("a", "b"), ("b", "a"), ("b", "b") })
        {
            var warehouse = new Warehouse(region, code);
            warehouse.AddShelf();
            warehouse.AddShelf();
            dbContext.Warehouses.Add(warehouse);
        }
        dbContext.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    private WarehouseDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlite(_connection).Options);

    [Fact]
    public async Task 複合キーで参照する子エンティティの変更_その親の集約ルートのVersionだけが更新される()
    {
        await using (var dbContext = CreateContext())
        {
            var warehouses = await dbContext.Warehouses.Include(x => x.Shelves).ToListAsync(TestContext.Current.CancellationToken);
            warehouses.Single(x => x is { Region: "a", Code: "b" }).Shelves[0].ChangeCapacity(5);
            warehouses.Single(x => x is { Region: "b", Code: "a" }).Shelves[0].ChangeCapacity(5);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var readContext = CreateContext();
        var saved = await readContext.Warehouses.ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, saved.Count);
        Assert.All(saved, x => Assert.Equal(x.Region != x.Code ? 1 : 0, x.Version));
    }
}
