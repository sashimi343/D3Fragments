namespace D3Fragments.Application.Tests;

public class NoResponseRequestHandlerTests
{
    private sealed class RecordingHandler : IRequestHandler<NoResponseCommand>
    {
        public NoResponseCommand? Request { get; private set; }

        public CancellationToken Token { get; private set; }

        public Task HandleAsync(NoResponseCommand request, CancellationToken cancellationToken)
        {
            Request = request;
            Token = cancellationToken;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Unitを返すHandlerとして呼び出すと_HandleAsyncにリクエストとキャンセルトークンを渡してUnitを返す()
    {
        var handler = new RecordingHandler();
        IRequestHandler<NoResponseCommand, Unit> asUnitHandler = handler;
        var request = new NoResponseCommand();
        using var cts = new CancellationTokenSource();

        var response = await asUnitHandler.HandleAsync(request, cts.Token);

        Assert.Equal(Unit.Value, response);
        Assert.Same(request, handler.Request);
        Assert.Equal(cts.Token, handler.Token);
    }
}
