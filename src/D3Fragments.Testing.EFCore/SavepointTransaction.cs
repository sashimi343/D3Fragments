using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace D3Fragments.Testing.EFCore;

// テストのトランザクションの中では新しいトランザクションを開始できないため、EfUnitOfWorkのトランザクションをセーブポイントで再現する。
// 入れ子の拒否・イベントの保留・失敗時の破棄は本番と同じEfUnitOfWorkが行う。EfUnitOfWorkはCommitAsyncとDisposeAsyncだけを使う
internal sealed class SavepointTransaction(IDbContextTransaction transaction) : IDbContextTransaction
{
    private const string SavepointName = "d3fragments_transactional_command";

    private bool _committed;

    public Guid TransactionId => transaction.TransactionId;

    public static async Task<IDbContextTransaction> BeginAsync(DbContext dbContext, CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction!;
        await transaction.CreateSavepointAsync(SavepointName, cancellationToken).ConfigureAwait(false);
        return new SavepointTransaction(transaction);
    }

    public void Commit() => _committed = true;

    public Task CommitAsync(CancellationToken cancellationToken = default)
    {
        Commit();
        return Task.CompletedTask;
    }

    public void Rollback() => throw new NotSupportedException();

    public Task RollbackAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

    // 本番のトランザクションと同じく、Commitせずに破棄したらロールバックする
    public void Dispose()
    {
        if (!_committed)
        {
            transaction.RollbackToSavepoint(SavepointName);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_committed)
        {
            await transaction.RollbackToSavepointAsync(SavepointName, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
