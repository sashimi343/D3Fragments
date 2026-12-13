namespace D3Fragments.EFCore.Tests;

public class RepositoryBaseTests
{
    [Fact]
    public async Task 追加_取得_件数_存在確認_削除ができる()
    {
        using var database = new SqliteTestDatabase();
        var member = new Member(Email.Create("a@example.com"), null, TestColor.Red, null);
        await using (var dbContext = database.CreateContext())
        {
            new MemberRepository(dbContext).Add(member);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var dbContext = database.CreateContext())
        {
            var repository = new MemberRepository(dbContext);

            Assert.Equal(1, await repository.CountAsync(CancellationToken.None));
            Assert.True(await repository.ExistsAsync(member.Id, CancellationToken.None));
            Assert.False(await repository.ExistsAsync(UuidV7.NewUuidV7(), CancellationToken.None));

            var loaded = await repository.FindAsync(member.Id, CancellationToken.None);
            Assert.NotNull(loaded);
            repository.Delete(loaded.Delete());
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var dbContext = database.CreateContext())
        {
            var repository = new MemberRepository(dbContext);
            Assert.False(await repository.ExistsAsync(member.Id, CancellationToken.None));
            Assert.Null(await repository.FindAsync(member.Id, CancellationToken.None));
        }
    }
}
