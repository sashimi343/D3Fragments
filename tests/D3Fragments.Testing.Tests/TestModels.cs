namespace D3Fragments.Testing.Tests;

internal sealed record OrderPlaced(DateTimeOffset OccurredAt) : IDomainEvent;

internal sealed record OrderCanceled(DateTimeOffset OccurredAt) : IDomainEvent;

internal sealed class Order : AggregateRoot
{
    public Order(DateTimeOffset placedAt)
    {
        AddDomainEvent(new OrderPlaced(placedAt));
    }

    public void Cancel(DateTimeOffset canceledAt) => AddDomainEvent(new OrderCanceled(canceledAt));
}
