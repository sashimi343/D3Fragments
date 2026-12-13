namespace D3Fragments.Testing.Tests;

public class DomainEventExtensionsTests
{
    [Fact]
    public void PopDomainEvents_保持しているイベントを発行順に返して破棄する()
    {
        var order = new Order(TestTime.Now);
        order.Cancel(TestTime.Now);

        var events = order.PopDomainEvents();

        Assert.Collection(events, e => Assert.IsType<OrderPlaced>(e), e => Assert.IsType<OrderCanceled>(e));
        Assert.Empty(order.PopDomainEvents());
    }

    [Fact]
    public void PopDomainEvents_nullの場合は例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => DomainEventExtensions.PopDomainEvents(null!));
    }
}
