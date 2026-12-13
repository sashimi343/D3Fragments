using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace D3Fragments.Application.Tests;

// Unit of Workへの呼び出しを順に記録し、トランザクションのCommit・Rollbackも記録する
internal sealed class RecordingUnitOfWork : IUnitOfWork
{
    public List<string> Calls { get; } = [];

    // 指定した回数目の保存で例外をスローする（1始まり）
    public Dictionary<int, Exception> SaveFailures { get; } = [];

    private int _saveCount;

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        Calls.Add("Save");
        return SaveFailures.TryGetValue(++_saveCount, out var exception) ? throw exception : Task.FromResult(1);
    }

    public void DiscardChanges() => Calls.Add("Discard");

    public async Task<TResponse> ExecuteInTransactionAsync<TResponse>(Func<CancellationToken, Task<TResponse>> action, CancellationToken cancellationToken)
    {
        Calls.Add("Begin");
        try
        {
            var response = await action(cancellationToken);
            Calls.Add("Commit");
            return response;
        }
        catch
        {
            Calls.Add("Rollback");
            throw;
        }
    }
}

internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, EventId EventId, Exception? Exception, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, eventId, exception, formatter(state, exception)));
}

// 実行のたびに、指定した例外を順にスローする（尽きたら成功する）Handler
internal sealed class ScriptedHandler<TRequest>(params Exception[] exceptions) : IRequestHandler<TRequest, int>
    where TRequest : IRequest<int>
{
    public int CallCount { get; private set; }

    public Task<int> HandleAsync(TRequest request, CancellationToken cancellationToken)
    {
        CallCount++;
        return CallCount <= exceptions.Length ? throw exceptions[CallCount - 1] : Task.FromResult(CallCount);
    }
}

internal sealed record SaveOnFailureCommand : ICommand<int>, ISaveChangesOnFailure;

internal sealed record TransactionalSaveOnFailureCommand : ICommand<int>, ITransactionalCommand, ISaveChangesOnFailure;

internal sealed record PlainTransactionalCommand : ICommand<int>, ITransactionalCommand;

internal sealed record RetryCommand : ICommand<int>, IRetryOnConflict;

internal sealed record TransactionalRetryCommand : ICommand<int>, ITransactionalCommand, IRetryOnConflict;

internal sealed record PlainCommand : ICommand<int>;

public class CommandExecutionPolicyTests
{
    private static ConcurrencyConflictOccurredException Conflict() => new("conflict", new InvalidOperationException());

    private static (RequestExecutor<TRequest, int> Executor, RecordingUnitOfWork UnitOfWork, RecordingLogger<RetryOnConflictBehavior<TRequest, int>> Logger) CreateExecutor<TRequest>(
        IRequestHandler<TRequest, int> handler,
        D3FragmentsApplicationOptions? options = null)
        where TRequest : IRequest<int>
    {
        var unitOfWork = new RecordingUnitOfWork();
        var logger = new RecordingLogger<RetryOnConflictBehavior<TRequest, int>>();
        IPipelineBehavior<TRequest, int>[] behaviors =
        [
            new UnitOfWorkBehavior<TRequest, int>(unitOfWork),
            new TransactionBehavior<TRequest, int>(unitOfWork),
            new RetryOnConflictBehavior<TRequest, int>(unitOfWork, Options.Create(options ?? new()), logger),
        ];
        return (new RequestExecutor<TRequest, int>(handler, behaviors), unitOfWork, logger);
    }

    [Fact]
    public async Task 失敗時に保存するCommand_DomainExceptionなら保存してから同じ例外を再スローする()
    {
        var failure = new DomainValidationException("ng");
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<SaveOnFailureCommand>(failure));

        var thrown = await Assert.ThrowsAsync<DomainValidationException>(() => executor.ExecuteAsync(new SaveOnFailureCommand(), CancellationToken.None));

        Assert.Same(failure, thrown);
        Assert.Equal(["Save"], unitOfWork.Calls);
    }

    [Fact]
    public async Task 失敗時に保存するCommand_DomainException以外の例外なら保存せず破棄する()
    {
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<SaveOnFailureCommand>(new InvalidOperationException()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(new SaveOnFailureCommand(), CancellationToken.None));

        Assert.Equal(["Discard"], unitOfWork.Calls);
    }

    [Fact]
    public async Task 失敗時に保存するCommand_失敗時の保存が失敗したら破棄して保存の例外をスローする()
    {
        var saveFailure = new InvalidOperationException("save");
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<SaveOnFailureCommand>(new DomainValidationException("ng")));
        unitOfWork.SaveFailures[1] = saveFailure;

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(new SaveOnFailureCommand(), CancellationToken.None));

        Assert.Same(saveFailure, thrown);
        Assert.Equal(["Save", "Discard"], unitOfWork.Calls);
    }

    [Fact]
    public async Task 成功時の保存が失敗したら破棄して保存の例外をスローする()
    {
        var saveFailure = new InvalidOperationException("save");
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<PlainCommand>());
        unitOfWork.SaveFailures[1] = saveFailure;

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(new PlainCommand(), CancellationToken.None));

        Assert.Same(saveFailure, thrown);
        Assert.Equal(["Save", "Discard"], unitOfWork.Calls);
    }

    [Fact]
    public async Task 失敗時に保存するトランザクション付きCommand_DomainExceptionなら保存してCommitしてから同じ例外を再スローする()
    {
        var failure = new DomainValidationException("ng");
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<TransactionalSaveOnFailureCommand>(failure));

        var thrown = await Assert.ThrowsAsync<DomainValidationException>(() => executor.ExecuteAsync(new TransactionalSaveOnFailureCommand(), CancellationToken.None));

        Assert.Same(failure, thrown);
        Assert.Equal(["Begin", "Save", "Commit"], unitOfWork.Calls);
    }

    [Fact]
    public async Task 失敗時に保存するトランザクション付きCommand_成功時は保存してCommitし応答を返す()
    {
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<TransactionalSaveOnFailureCommand>());

        var response = await executor.ExecuteAsync(new TransactionalSaveOnFailureCommand(), CancellationToken.None);

        Assert.Equal(1, response);
        Assert.Equal(["Begin", "Save", "Commit"], unitOfWork.Calls);
    }

    [Fact]
    public async Task 失敗時に保存するトランザクション付きCommand_DomainException以外の例外ならロールバックする()
    {
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<TransactionalSaveOnFailureCommand>(new InvalidOperationException()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(new TransactionalSaveOnFailureCommand(), CancellationToken.None));

        Assert.Equal(["Begin", "Discard", "Rollback"], unitOfWork.Calls);
    }

    // 保存そのものがDomainException（競合など）で失敗した場合は、変更が保存されていないためCommitしない
    [Fact]
    public async Task 失敗時に保存するトランザクション付きCommand_保存がDomainExceptionで失敗したらロールバックする()
    {
        var saveFailure = new ConflictOccurredException("conflict");
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<TransactionalSaveOnFailureCommand>(new DomainValidationException("ng")));
        unitOfWork.SaveFailures[1] = saveFailure;

        var thrown = await Assert.ThrowsAsync<ConflictOccurredException>(() => executor.ExecuteAsync(new TransactionalSaveOnFailureCommand(), CancellationToken.None));

        Assert.Same(saveFailure, thrown);
        Assert.Equal(["Begin", "Save", "Discard", "Rollback"], unitOfWork.Calls);
    }

    [Fact]
    public async Task 失敗時に保存するトランザクション付きCommand_成功時の保存がDomainExceptionで失敗したらロールバックする()
    {
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<TransactionalSaveOnFailureCommand>());
        unitOfWork.SaveFailures[1] = new ConflictOccurredException("conflict");

        await Assert.ThrowsAsync<ConflictOccurredException>(() => executor.ExecuteAsync(new TransactionalSaveOnFailureCommand(), CancellationToken.None));

        Assert.Equal(["Begin", "Save", "Discard", "Rollback"], unitOfWork.Calls);
    }

    [Fact]
    public async Task 失敗時に保存しないトランザクション付きCommand_DomainExceptionならロールバックする()
    {
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<PlainTransactionalCommand>(new DomainValidationException("ng")));

        await Assert.ThrowsAsync<DomainValidationException>(() => executor.ExecuteAsync(new PlainTransactionalCommand(), CancellationToken.None));

        Assert.Equal(["Begin", "Discard", "Rollback"], unitOfWork.Calls);
    }

    [Fact]
    public async Task 競合時にやり直すCommand_保存時の競合なら破棄してやり直し成功した応答を返す()
    {
        var (executor, unitOfWork, logger) = CreateExecutor(new ScriptedHandler<RetryCommand>());
        unitOfWork.SaveFailures[1] = Conflict();

        var response = await executor.ExecuteAsync(new RetryCommand(), CancellationToken.None);

        Assert.Equal(2, response);
        Assert.Equal(["Save", "Discard", "Discard", "Save"], unitOfWork.Calls);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal(new EventId(1003, "ConflictRetried"), entry.EventId);
        Assert.Same(unitOfWork.SaveFailures[1], entry.Exception);
        Assert.Contains(typeof(RetryCommand).FullName!, entry.Message, StringComparison.Ordinal);
        Assert.Contains("(1/3)", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 競合時にやり直すトランザクション付きCommand_トランザクションごとやり直す()
    {
        var (executor, unitOfWork, _) = CreateExecutor(new ScriptedHandler<TransactionalRetryCommand>());
        unitOfWork.SaveFailures[1] = Conflict();

        await executor.ExecuteAsync(new TransactionalRetryCommand(), CancellationToken.None);

        Assert.Equal(["Begin", "Save", "Discard", "Rollback", "Discard", "Begin", "Save", "Commit"], unitOfWork.Calls);
    }

    [Fact]
    public async Task 競合時にやり直すCommand_上限まで競合したら最後の競合の例外をスローする()
    {
        var last = Conflict();
        var (executor, _, logger) = CreateExecutor(new ScriptedHandler<RetryCommand>(Conflict(), Conflict(), last), new D3FragmentsApplicationOptions { MaxConflictRetryCount = 2 });

        var thrown = await Assert.ThrowsAsync<ConcurrencyConflictOccurredException>(() => executor.ExecuteAsync(new RetryCommand(), CancellationToken.None));

        Assert.Same(last, thrown);
        Assert.Equal(2, logger.Entries.Count);
        Assert.Contains("(2/2)", logger.Entries[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 競合時にやり直すCommand_上限回数が0ならやり直さない()
    {
        var handler = new ScriptedHandler<RetryCommand>(Conflict());
        var (executor, _, logger) = CreateExecutor(handler, new D3FragmentsApplicationOptions { MaxConflictRetryCount = 0 });

        await Assert.ThrowsAsync<ConcurrencyConflictOccurredException>(() => executor.ExecuteAsync(new RetryCommand(), CancellationToken.None));

        Assert.Equal(1, handler.CallCount);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task 競合時にやり直すCommand_明示的にスローされたConflictOccurredExceptionではやり直さない()
    {
        var handler = new ScriptedHandler<RetryCommand>(new ConflictOccurredException("conflict"));
        var (executor, _, logger) = CreateExecutor(handler);

        await Assert.ThrowsAsync<ConflictOccurredException>(() => executor.ExecuteAsync(new RetryCommand(), CancellationToken.None));

        Assert.Equal(1, handler.CallCount);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task 競合時にやり直さないCommand_保存時の競合でもやり直さない()
    {
        var handler = new ScriptedHandler<PlainCommand>(Conflict());
        var (executor, _, logger) = CreateExecutor(handler);

        await Assert.ThrowsAsync<ConcurrencyConflictOccurredException>(() => executor.ExecuteAsync(new PlainCommand(), CancellationToken.None));

        Assert.Equal(1, handler.CallCount);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public void やり直しのBehaviorはトランザクションより外側で実行される()
    {
        var unitOfWork = new RecordingUnitOfWork();
        var retry = new RetryOnConflictBehavior<RetryCommand, int>(unitOfWork, Options.Create(new D3FragmentsApplicationOptions()), new RecordingLogger<RetryOnConflictBehavior<RetryCommand, int>>());

        Assert.True(retry.Order < new TransactionBehavior<RetryCommand, int>(unitOfWork).Order);
    }

    [Fact]
    public void やり直しの上限回数に負の値は設定できない()
    {
        var options = new D3FragmentsApplicationOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxConflictRetryCount = -1);
        Assert.Equal(3, options.MaxConflictRetryCount);
    }

    [Fact]
    public void マーカーはCommandとして識別される()
    {
        Assert.IsAssignableFrom<IBaseCommand>(new SaveOnFailureCommand());
        Assert.IsAssignableFrom<IBaseCommand>(new RetryCommand());
    }
}
