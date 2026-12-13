namespace D3Fragments.Application.Tests;

public class RequestExecutorTests
{
    private sealed class RecordingHandler : IRequestHandler<NoopCommand, Result>
    {
        public Task<Result> HandleAsync(NoopCommand request, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
    }

    private sealed class OrderRecordingBehavior(int order, List<int> executionOrder) : IPipelineBehavior<NoopCommand, Result>
    {
        public int Order => order;

        public async Task<Result> HandleAsync(NoopCommand request, RequestHandlerDelegate<Result> next, CancellationToken cancellationToken)
        {
            executionOrder.Add(order);
            return await next(cancellationToken);
        }
    }

    [Fact]
    public async Task Behaviorは値が小さいものほど外側で実行される()
    {
        var executionOrder = new List<int>();
        var behaviors = new IPipelineBehavior<NoopCommand, Result>[]
        {
            new OrderRecordingBehavior(300, executionOrder),
            new OrderRecordingBehavior(100, executionOrder),
            new OrderRecordingBehavior(200, executionOrder),
        };
        var executor = new RequestExecutor<NoopCommand, Result>(new RecordingHandler(), behaviors);

        await executor.ExecuteAsync(new NoopCommand(), CancellationToken.None);

        Assert.Equal([100, 200, 300], executionOrder);
    }
}
