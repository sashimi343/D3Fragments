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

    // 両方を同時に変更すると、互いに取り違えても結果が同じになり検出できないため、1件ずつ変更する
    [Theory]
    [InlineData("a", "b")]
    [InlineData("b", "a")]
    public async Task 複合キーで参照する子エンティティの変更_その親の集約ルートのVersionだけが更新される(string region, string code)
    {
        await using (var dbContext = CreateContext())
        {
            var warehouses = await dbContext.Warehouses.Include(x => x.Shelves).ToListAsync(TestContext.Current.CancellationToken);
            warehouses.Single(x => x.Region == region && x.Code == code).Shelves[0].ChangeCapacity(5);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var readContext = CreateContext();
        var saved = await readContext.Warehouses.ToListAsync(TestContext.Current.CancellationToken);
        var updated = Assert.Single(saved, x => x.Version != 0);
        Assert.Equal((region, code, 1), (updated.Region, updated.Code, updated.Version));
    }
}
