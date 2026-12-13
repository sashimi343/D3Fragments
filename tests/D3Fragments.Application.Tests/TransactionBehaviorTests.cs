namespace D3Fragments.Application.Tests;

public class TransactionBehaviorTests
{
    [Fact]
    public async Task ITransactionalCommandではない場合はExecuteInTransactionAsyncを呼ばない()
    {
        var unitOfWork = new FakeUnitOfWork();
        var behavior = new TransactionBehavior<NoopCommand, Result>(unitOfWork);
        var called = false;

        await behavior.HandleAsync(new NoopCommand(), _ =>
        {
            called = true;
            return Task.FromResult(Result.Success());
        }, CancellationToken.None);

        Assert.True(called);
        Assert.False(unitOfWork.DiscardChangesCalled);
    }

    [Fact]
    public async Task ITransactionalCommandの場合はHandlerが例外を投げるとDiscardChangesが呼ばれる()
    {
        var unitOfWork = new FakeUnitOfWork();
        var behavior = new TransactionBehavior<TransactionalCommand, Result>(unitOfWork);

        await Assert.ThrowsAsync<DomainFailureException>(() =>
            behavior.HandleAsync(new TransactionalCommand(), _ => throw new DomainFailureException(), CancellationToken.None));

        Assert.True(unitOfWork.DiscardChangesCalled);
    }
}
