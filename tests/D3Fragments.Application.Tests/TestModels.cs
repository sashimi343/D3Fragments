namespace D3Fragments.Application.Tests;

internal sealed class FakeUnitOfWork : IUnitOfWork
{
    public bool SaveChangesCalled { get; private set; }

    public bool DiscardChangesCalled { get; private set; }

    public CancellationToken SaveChangesToken { get; private set; }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        SaveChangesCalled = true;
        SaveChangesToken = cancellationToken;
        return Task.FromResult(1);
    }

    public void DiscardChanges() => DiscardChangesCalled = true;

    public async Task<TResponse> ExecuteInTransactionAsync<TResponse>(
        Func<CancellationToken, Task<TResponse>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            return await action(cancellationToken);
        }
        catch
        {
            DiscardChanges();
            throw;
        }
    }
}

internal sealed record NoopCommand : ICommand<Result>;

internal sealed record NoopQuery : IQuery<Result>;

internal sealed record PlainRequest : IRequest<Result>;

internal sealed record TransactionalCommand : IRequest<Result>, ITransactionalCommand;

internal sealed class DomainFailureException() : Exception("ng");

internal sealed record NoResponseCommand : ICommand;
