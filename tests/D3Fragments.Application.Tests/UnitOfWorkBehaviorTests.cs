namespace D3Fragments.Application.Tests;

public class UnitOfWorkBehaviorTests
{
    [Fact]
    public async Task Command成功時はSaveChangesが呼ばれる()
    {
        var unitOfWork = new FakeUnitOfWork();
        var behavior = new UnitOfWorkBehavior<NoopCommand, Result>(unitOfWork);

        await behavior.HandleAsync(new NoopCommand(), _ => Task.FromResult(Result.Success()), CancellationToken.None);

        Assert.True(unitOfWork.SaveChangesCalled);
        Assert.False(unitOfWork.DiscardChangesCalled);
    }

    [Fact]
    public async Task Handlerが例外を投げた場合はDiscardChangesが呼ばれSaveChangesは呼ばれない()
    {
        var unitOfWork = new FakeUnitOfWork();
        var behavior = new UnitOfWorkBehavior<NoopCommand, Result>(unitOfWork);

        await Assert.ThrowsAsync<DomainFailureException>(() =>
            behavior.HandleAsync(new NoopCommand(), _ => throw new DomainFailureException(), CancellationToken.None));

        Assert.False(unitOfWork.SaveChangesCalled);
        Assert.True(unitOfWork.DiscardChangesCalled);
    }

    [Fact]
    public async Task Query実行時はSaveChangesもDiscardChangesも呼ばれない()
    {
        var unitOfWork = new FakeUnitOfWork();
        var behavior = new UnitOfWorkBehavior<NoopQuery, Result>(unitOfWork);

        await behavior.HandleAsync(new NoopQuery(), _ => Task.FromResult(Result.Success()), CancellationToken.None);

        Assert.False(unitOfWork.SaveChangesCalled);
        Assert.False(unitOfWork.DiscardChangesCalled);
    }

    // CommandとQueryのどちらのマーカーもない場合、変更が黙って失われないよう保存する
    [Fact]
    public async Task IRequestを直接実装したリクエストはCommandと同様に保存される()
    {
        var unitOfWork = new FakeUnitOfWork();
        var behavior = new UnitOfWorkBehavior<PlainRequest, Result>(unitOfWork);

        await behavior.HandleAsync(new PlainRequest(), _ => Task.FromResult(Result.Success()), CancellationToken.None);

        Assert.True(unitOfWork.SaveChangesCalled);
    }

    // Handlerの完了後に呼び出し元がキャンセルしても、保存を中断させない
    [Fact]
    public async Task Handlerには呼び出し元のキャンセルトークンを渡し_保存には渡さない()
    {
        var unitOfWork = new FakeUnitOfWork();
        var behavior = new UnitOfWorkBehavior<NoopCommand, Result>(unitOfWork);
        using var cts = new CancellationTokenSource();
        var handlerToken = CancellationToken.None;

        await behavior.HandleAsync(new NoopCommand(), ct =>
        {
            handlerToken = ct;
            return Task.FromResult(Result.Success());
        }, cts.Token);

        Assert.Equal(cts.Token, handlerToken);
        Assert.True(unitOfWork.SaveChangesCalled);
        Assert.False(unitOfWork.SaveChangesToken.CanBeCanceled);
    }
}
