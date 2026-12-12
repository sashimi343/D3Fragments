using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace D3Fragments.EFCore.Tests;

internal sealed class TeamRepository(TeamDbContext dbContext) : RepositoryBase<TeamDbContext, Team>(dbContext)
{
    protected override IQueryable<Team> AggregateQuery => Set.Include(x => x.Members);

    public Task<Team?> FindByMemberNumberAsync(int number, CancellationToken cancellationToken) =>
        AggregateQuery.SingleOrDefaultAsync(x => x.Members.Any(m => m.Number == number), cancellationToken);
}

public sealed class AggregateQueryTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Team _team = new();

    public AggregateQueryTests()
    {
        _connection.Open();
        using var dbContext = CreateContext();
        dbContext.Database.EnsureCreated();
        _team.AddMember(1);
        _team.AddMember(2);
        dbContext.Teams.Add(_team);
        dbContext.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    private TeamDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<TeamDbContext>().UseSqlite(_connection).Options);

    [Fact]
    public async Task AggregateQuery_FindAsyncと独自メソッドとFindOrThrowAsyncが子エンティティを読み込む()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using (var dbContext = CreateContext())
        {
            var found = await new TeamRepository(dbContext).FindAsync(_team.Id, cancellationToken);
            Assert.NotNull(found);
            Assert.Equal(2, found.Members.Count);
        }

        await using (var dbContext = CreateContext())
        {
            var found = await new TeamRepository(dbContext).FindByMemberNumberAsync(1, cancellationToken);
            Assert.NotNull(found);
            Assert.Equal(2, found.Members.Count);
        }

        await using (var dbContext = CreateContext())
        {
            var found = await new TeamRepository(dbContext).FindOrThrowAsync(_team.Id, cancellationToken);
            Assert.Equal(2, found.Members.Count);
        }
    }

    [Fact]
    public async Task FindAsync_存在しなければnullを返しFindOrThrowAsyncは例外をスローする()
    {
        await using var dbContext = CreateContext();
        var repository = new TeamRepository(dbContext);
        var id = UuidV7.NewUuidV7();

        Assert.Null(await repository.FindAsync(id, TestContext.Current.CancellationToken));
        var exception = await Assert.ThrowsAsync<EntityNotFoundException>(() => repository.FindOrThrowAsync(id, TestContext.Current.CancellationToken));
        Assert.Contains(nameof(Team), exception.Message);
        Assert.Contains(id.ToString(), exception.Message);
    }

    [Fact]
    public async Task FindAsync_追跡中の集約でもクエリを発行して同じインスタンスに子エンティティを読み込む()
    {
        await using var dbContext = CreateContext();
        var tracked = await dbContext.Teams.SingleAsync(x => x.Id == _team.Id, TestContext.Current.CancellationToken);
        Assert.Empty(tracked.Members);

        var found = await new TeamRepository(dbContext).FindAsync(_team.Id, TestContext.Current.CancellationToken);

        // 子エンティティが読み込まれたことで、追跡中でもクエリが発行されたことを確かめる
        Assert.Same(tracked, found);
        Assert.Equal(2, tracked.Members.Count);
    }

    [Fact]
    public async Task FindAsync_追加済みで未保存の集約は見つからない()
    {
        await using var dbContext = CreateContext();
        var repository = new TeamRepository(dbContext);
        var team = new Team();
        repository.Add(team);

        Assert.Null(await repository.FindAsync(team.Id, TestContext.Current.CancellationToken));
    }
}
