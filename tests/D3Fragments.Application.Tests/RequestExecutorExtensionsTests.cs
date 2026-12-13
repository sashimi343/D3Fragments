namespace D3Fragments.Application.Tests;

file sealed class FakeNoResponseExecutor(Func<Task> action) : IRequestExecutor<NoResponseCommand, Unit>
{
    public async Task<Unit> ExecuteAsync(NoResponseCommand request, CancellationToken cancellationToken)
    {
        await action();
        return Unit.Value;
    }
}

file sealed class FakeExecutor(Func<Task<int>> action) : IRequestExecutor<FakeQuery, int>
{
    public Task<int> ExecuteAsync(FakeQuery request, CancellationToken cancellationToken) => action();
}

internal sealed record FakeQuery : IQuery<int>;

public class RequestExecutorExtensionsTests
{
    [Fact]
    public async Task TryExecuteAsync_成功時はレスポンスを保持する成功結果を返す()
    {
        var result = await new FakeExecutor(() => Task.FromResult(42)).TryExecuteAsync(new FakeQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task TryExecuteAsync_DomainExceptionは失敗結果に変換する()
    {
        var error = Error.Conflict("ng", target: "Name");

        var result = await new FakeExecutor(() => throw new DomainException(error)).TryExecuteAsync(new FakeQuery(), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Same(error, Assert.Single(result.Errors));
    }

    [Fact]
    public async Task TryExecuteAsync_DomainException以外の例外はそのまま伝播する()
    {
        var executor = new FakeExecutor(() => throw new InvalidOperationException());

        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.TryExecuteAsync(new FakeQuery(), CancellationToken.None));
    }

    [Fact]
    public async Task TryExecuteAsync_応答の無いCommandの成功時は成功結果を返す()
    {
        var executed = false;
        var executor = new FakeNoResponseExecutor(() =>
        {
            executed = true;
            return Task.CompletedTask;
        });

        Result result = await executor.TryExecuteAsync(new NoResponseCommand(), CancellationToken.None);

        Assert.True(executed);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task TryExecuteAsync_応答の無いCommandのDomainExceptionは失敗結果に変換する()
    {
        var error = Error.Conflict("ng", target: "Name");

        var result = await new FakeNoResponseExecutor(() => throw new DomainException(error)).TryExecuteAsync(new NoResponseCommand(), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Same(error, Assert.Single(result.Errors));
    }

    [Fact]
    public async Task TryExecuteAsync_応答の無いCommandのDomainException以外の例外はそのまま伝播する()
    {
        var executor = new FakeNoResponseExecutor(() => throw new InvalidOperationException());

        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.TryExecuteAsync(new NoResponseCommand(), CancellationToken.None));
    }
}
