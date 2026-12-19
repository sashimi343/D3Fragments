namespace D3Fragments.Testing.EFCore.Tests;

// EfUnitOfWork が使わない同期版のメンバも、IDbContextTransaction として正しく振る舞うことを検証する
public sealed class SavepointTransactionTests(PostgreSqlFixture fixture)
    : TransactionalTestBase<TestDbContext, PostgreSqlFixture>(fixture)
{
    [Fact]
    public async Task Dispose_Commitせずに破棄した場合はセーブポイントまでロールバックする()
    {
        var name = TestData.Unique("rolled-back");
        var transaction = await SavepointTransaction.BeginAsync(DbContext, TestContext.Current.CancellationToken);
        await SeedAsync(Order.Place(name));

        transaction.Dispose();

        await AssertEntityNotExistsAsync<Order>(x => x.Name == name);
    }

    [Fact]
    public async Task Dispose_Commitした後に破棄した場合はロールバックしない()
    {
        var name = TestData.Unique("committed");
        var transaction = await SavepointTransaction.BeginAsync(DbContext, TestContext.Current.CancellationToken);
        await SeedAsync(Order.Place(name));

        transaction.Commit();
        transaction.Dispose();

        await AssertEntityExistsAsync<Order>(x => x.Name == name);
    }

    [Fact]
    public async Task テストのトランザクションのIDを返しトランザクション全体のロールバックには対応しない()
    {
        var transaction = await SavepointTransaction.BeginAsync(DbContext, TestContext.Current.CancellationToken);

        Assert.Equal(DbContext.Database.CurrentTransaction!.TransactionId, transaction.TransactionId);
        Assert.Throws<NotSupportedException>(transaction.Rollback);
        await Assert.ThrowsAsync<NotSupportedException>(() => transaction.RollbackAsync(TestContext.Current.CancellationToken));
    }
}
