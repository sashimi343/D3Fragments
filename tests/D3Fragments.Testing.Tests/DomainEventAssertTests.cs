using D3Fragments.Application;

using Xunit.Sdk;

namespace D3Fragments.Testing.Tests;

public class DomainEventAssertTests
{
    [Fact]
    public void Raised_集約が保持するイベントを返す()
    {
        var order = new Order(TestTime.Now);

        Assert.Equal(TestTime.Now, DomainEventAssert.Raised<OrderPlaced>(order).OccurredAt);
        DomainEventAssert.NotRaised<OrderCanceled>(order);
    }

    [Fact]
    public void Raised_イベントがない場合や複数ある場合は失敗する()
    {
        IDomainEvent[] events = [new OrderPlaced(TestTime.Now), new OrderPlaced(TestTime.Now)];

        Assert.ThrowsAny<XunitException>(() => DomainEventAssert.Raised<OrderCanceled>(events));
        Assert.ThrowsAny<XunitException>(() => DomainEventAssert.Raised<OrderPlaced>(events));
        Assert.ThrowsAny<XunitException>(() => DomainEventAssert.NotRaised<OrderPlaced>(events));
    }

    [Fact]
    public void NotRaised_集約が指定したイベントを保持している場合は失敗する()
    {
        Assert.ThrowsAny<XunitException>(() => DomainEventAssert.NotRaised<OrderPlaced>(new Order(TestTime.Now)));
    }

    [Fact]
    public void 各アサーション_nullの集約は例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => DomainEventAssert.Raised<OrderPlaced>((IHasDomainEvents)null!));
        Assert.Throws<ArgumentNullException>(() => DomainEventAssert.NotRaised<OrderPlaced>((IHasDomainEvents)null!));
    }

    [Fact]
    public async Task SpyDomainEventDispatcher_ディスパッチしたイベントを段階ごとに記録する()
    {
        var spy = new SpyDomainEventDispatcher();
        IDomainEventDispatcher dispatcher = spy;

        await dispatcher.DispatchBeforeCommitAsync(new OrderPlaced(TestTime.Now), TestContext.Current.CancellationToken);

        DomainEventAssert.Raised<OrderPlaced>(spy.BeforeCommitEvents);
        Assert.Empty(spy.AfterCommitEvents);

        await dispatcher.DispatchAfterCommitAsync(new OrderPlaced(TestTime.Now));

        DomainEventAssert.Raised<OrderPlaced>(spy.AfterCommitEvents);
    }
}
