using System.Globalization;

using Microsoft.Extensions.DependencyInjection;

namespace D3Fragments.Application.Tests;

public class RequestExecutorTests
{
    private sealed class RecordingHandler : IRequestHandler<NoopCommand, Result>
    {
        public bool IsCalled { get; private set; }

        public Task<Result> HandleAsync(NoopCommand request, CancellationToken cancellationToken)
        {
            IsCalled = true;
            return Task.FromResult(Result.Success());
        }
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

    private sealed class SameOrderBehavior : IPipelineBehavior<NoopCommand, Result>
    {
        public int Order => 123;

        public Task<Result> HandleAsync(NoopCommand request, RequestHandlerDelegate<Result> next, CancellationToken cancellationToken) => next(cancellationToken);
    }

    private sealed class OuterBehavior(List<int> executionOrder) : IPipelineBehavior<NoopCommand, Result>
    {
        public int Order => 1;

        public Task<Result> HandleAsync(NoopCommand request, RequestHandlerDelegate<Result> next, CancellationToken cancellationToken)
        {
            executionOrder.Add(Order);
            return next(cancellationToken);
        }
    }

    private abstract class PassThroughBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
        where TRequest : IRequest<TResponse>
    {
        public int Order => 123;

        public Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken) => next(cancellationToken);
    }

    private sealed class CommandOnlyBehavior<TRequest, TResponse> : PassThroughBehavior<TRequest, TResponse>
        where TRequest : IRequest<TResponse>, IBaseCommand;

    private sealed class QueryOnlyBehavior<TRequest, TResponse> : PassThroughBehavior<TRequest, TResponse>
        where TRequest : IRequest<TResponse>, IQuery;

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

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    public async Task Orderが重複している場合は_BehaviorもHandlerも実行せずに例外をスローする(string culture)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        var executionOrder = new List<int>();
        var handler = new RecordingHandler();
        var behaviors = new IPipelineBehavior<NoopCommand, Result>[]
        {
            new SameOrderBehavior(),
            new OuterBehavior(executionOrder),
            new OrderRecordingBehavior(123, executionOrder),
        };
        var executor = new RequestExecutor<NoopCommand, Result>(handler, behaviors);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(new NoopCommand(), CancellationToken.None));

        Assert.Contains(typeof(NoopCommand).ToString(), exception.Message);
        Assert.Contains("123", exception.Message);
        Assert.Contains($"{typeof(SameOrderBehavior)}, {typeof(OrderRecordingBehavior)}", exception.Message);
        Assert.DoesNotContain(nameof(OuterBehavior), exception.Message);
        Assert.Empty(executionOrder);
        Assert.False(handler.IsCalled);
    }

    [Fact]
    public async Task 型制約で適用対象が分かれるBehavior同士は_Orderが同じでも実行できる()
    {
        var services = new ServiceCollection();
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(CommandOnlyBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(QueryOnlyBehavior<,>));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var behaviors = scope.ServiceProvider.GetServices<IPipelineBehavior<NoopCommand, Result>>().ToArray();
        var handler = new RecordingHandler();
        var executor = new RequestExecutor<NoopCommand, Result>(handler, behaviors);

        await executor.ExecuteAsync(new NoopCommand(), CancellationToken.None);

        Assert.IsType<CommandOnlyBehavior<NoopCommand, Result>>(Assert.Single(behaviors));
        Assert.True(handler.IsCalled);
    }
}
