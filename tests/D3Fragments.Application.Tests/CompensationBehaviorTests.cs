using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace D3Fragments.Application.Tests;

// 実行のたびに2つのステップ（結果を返すものと返さないもの）を実行し、指定した例外を順にスローする（尽きたら成功する）Handler
internal sealed class StepHandler<TRequest>(CompensationScope compensation, params Exception[] exceptions) : IRequestHandler<TRequest, int>
    where TRequest : IRequest<int>
{
    public List<string> Compensated { get; } = [];

    public List<CancellationToken> CompensationTokens { get; } = [];

    private int _callCount;

    public async Task<int> HandleAsync(TRequest request, CancellationToken cancellationToken)
    {
        var attempt = ++_callCount;
        await compensation.StepAsync(
            _ => Task.FromResult($"A{attempt}"),
            (id, ct) => Record(id, ct),
            cancellationToken);
        await compensation.StepAsync(
            _ => Task.CompletedTask,
            ct => Record($"B{attempt}", ct),
            cancellationToken);
        return attempt <= exceptions.Length ? throw exceptions[attempt - 1] : attempt;
    }

    private Task Record(string name, CancellationToken cancellationToken)
    {
        Compensated.Add(name);
        CompensationTokens.Add(cancellationToken);
        return Task.CompletedTask;
    }
}

internal sealed record CompensatingSaveOnFailureCommand : ICommand<int>, ICompensateOnSavedFailure;

internal sealed record CompensatingTransactionalSaveOnFailureCommand : ICommand<int>, ITransactionalCommand, ICompensateOnSavedFailure;

public class CompensationBehaviorTests
{
    private static ConcurrencyConflictOccurredException Conflict() => new("conflict", new InvalidOperationException());

    private sealed record Context<TRequest>(
        RequestExecutor<TRequest, int> Executor,
        StepHandler<TRequest> Handler,
        RecordingUnitOfWork UnitOfWork,
        RecordingLogger<CompensationBehavior<TRequest, int>> Logger)
        where TRequest : IRequest<int>;

    private static Context<TRequest> Create<TRequest>(params Exception[] exceptions)
        where TRequest : IRequest<int>
    {
        var compensation = new CompensationScope();
        var handler = new StepHandler<TRequest>(compensation, exceptions);
        var unitOfWork = new RecordingUnitOfWork();
        var logger = new RecordingLogger<CompensationBehavior<TRequest, int>>();
        var options = Options.Create(new D3FragmentsApplicationOptions());
        IPipelineBehavior<TRequest, int>[] behaviors =
        [
            new RetryOnConflictBehavior<TRequest, int>(unitOfWork, options, NullLogger<RetryOnConflictBehavior<TRequest, int>>.Instance),
            new CompensationBehavior<TRequest, int>(compensation, unitOfWork, options, logger),
            new TransactionBehavior<TRequest, int>(unitOfWork),
            new UnitOfWorkBehavior<TRequest, int>(unitOfWork),
        ];
        return new(new RequestExecutor<TRequest, int>(handler, behaviors), handler, unitOfWork, logger);
    }

    [Fact]
    public async Task 成功した場合は補償しない()
    {
        var context = Create<PlainTransactionalCommand>();

        await context.Executor.ExecuteAsync(new PlainTransactionalCommand(), CancellationToken.None);

        Assert.Empty(context.Handler.Compensated);
        Assert.Equal(["Begin", "Save", "Commit"], context.UnitOfWork.Calls);
    }

    [Fact]
    public async Task Handlerが例外をスローした場合は登録の逆順に補償して元の例外を再スローする()
    {
        var failure = new InvalidOperationException("handler");
        var context = Create<PlainCommand>(failure);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => context.Executor.ExecuteAsync(new PlainCommand(), CancellationToken.None));

        Assert.Same(failure, thrown);
        Assert.Equal(["B1", "A1"], context.Handler.Compensated);
    }

    [Fact]
    public async Task 補償処理には呼び出し元ではなくキャンセルできないトークンを渡す()
    {
        using var cts = new CancellationTokenSource();
        var context = Create<PlainCommand>(new InvalidOperationException());

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.Executor.ExecuteAsync(new PlainCommand(), cts.Token));

        Assert.All(context.Handler.CompensationTokens, x => Assert.False(x.CanBeCanceled));
    }

    [Fact]
    public async Task 保存が失敗した場合は補償する()
    {
        var saveFailure = new InvalidOperationException("save");
        var context = Create<PlainCommand>();
        context.UnitOfWork.SaveFailures[1] = saveFailure;

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => context.Executor.ExecuteAsync(new PlainCommand(), CancellationToken.None));

        Assert.Same(saveFailure, thrown);
        Assert.Equal(["B1", "A1"], context.Handler.Compensated);
    }

    [Fact]
    public async Task Commitが失敗した場合は補償する()
    {
        var commitFailure = new InvalidOperationException("commit");
        var context = Create<PlainTransactionalCommand>();
        context.UnitOfWork.CommitFailure = commitFailure;

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => context.Executor.ExecuteAsync(new PlainTransactionalCommand(), CancellationToken.None));

        Assert.Same(commitFailure, thrown);
        Assert.Equal(["Begin", "Save", "Rollback"], context.UnitOfWork.Calls);
        Assert.Equal(["B1", "A1"], context.Handler.Compensated);
    }

    [Fact]
    public async Task 補償処理が失敗した場合はログに出力して残りの補償を続け元の例外を再スローする()
    {
        var failure = new InvalidOperationException("handler");
        var compensationFailure = new InvalidOperationException("compensation");
        var compensation = new CompensationScope();
        var compensated = new List<string>();
        var logger = new RecordingLogger<CompensationBehavior<PlainCommand, int>>();
        var behavior = new CompensationBehavior<PlainCommand, int>(compensation, new RecordingUnitOfWork(), Options.Create(new D3FragmentsApplicationOptions()), logger);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => behavior.HandleAsync(new PlainCommand(), async ct =>
        {
            await compensation.StepAsync(_ => Task.CompletedTask, _ =>
            {
                compensated.Add("A");
                return Task.CompletedTask;
            }, ct);
            await compensation.StepAsync(_ => Task.CompletedTask, _ => throw compensationFailure, ct);
            throw failure;
        }, CancellationToken.None));

        Assert.Same(failure, thrown);
        Assert.Equal(["A"], compensated);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal(new EventId(1004, "CompensationFailed"), entry.EventId);
        Assert.Same(compensationFailure, entry.Exception);
        Assert.Contains(typeof(PlainCommand).FullName!, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 補償処理の失敗のイベントIDはオプションで変更できる()
    {
        var eventId = new EventId(9004, "Custom");
        var compensation = new CompensationScope();
        var logger = new RecordingLogger<CompensationBehavior<PlainCommand, int>>();
        var behavior = new CompensationBehavior<PlainCommand, int>(
            compensation,
            new RecordingUnitOfWork(),
            Options.Create(new D3FragmentsApplicationOptions { CompensationFailedEventId = eventId }),
            logger);

        await Assert.ThrowsAsync<DomainFailureException>(() => behavior.HandleAsync(new PlainCommand(), async ct =>
        {
            await compensation.StepAsync(_ => Task.CompletedTask, _ => throw new InvalidOperationException(), ct);
            throw new DomainFailureException();
        }, CancellationToken.None));

        Assert.Equal(eventId, Assert.Single(logger.Entries).EventId);
    }

    [Fact]
    public async Task 競合でやり直す場合は前回の試行のステップを補償してからやり直す()
    {
        var context = Create<RetryCommand>();
        context.UnitOfWork.SaveFailures[1] = Conflict();

        var response = await context.Executor.ExecuteAsync(new RetryCommand(), CancellationToken.None);

        Assert.Equal(2, response);
        Assert.Equal(["B1", "A1"], context.Handler.Compensated);
    }

    [Fact]
    public async Task 失敗時に保存するCommand_保存できた失敗は補償しない()
    {
        var context = Create<SaveOnFailureCommand>(new DomainValidationException("ng"));

        await Assert.ThrowsAsync<DomainValidationException>(() => context.Executor.ExecuteAsync(new SaveOnFailureCommand(), CancellationToken.None));

        Assert.Equal(["Save"], context.UnitOfWork.Calls);
        Assert.Empty(context.Handler.Compensated);
    }

    [Fact]
    public async Task 失敗時に保存するトランザクション付きCommand_Commitできた失敗は補償しない()
    {
        var context = Create<TransactionalSaveOnFailureCommand>(new DomainValidationException("ng"));

        await Assert.ThrowsAsync<DomainValidationException>(() => context.Executor.ExecuteAsync(new TransactionalSaveOnFailureCommand(), CancellationToken.None));

        Assert.Equal(["Begin", "Save", "Commit"], context.UnitOfWork.Calls);
        Assert.Empty(context.Handler.Compensated);
    }

    [Fact]
    public async Task 失敗時に保存するCommand_失敗時の保存が失敗した場合は補償する()
    {
        var context = Create<SaveOnFailureCommand>(new DomainValidationException("ng"));
        context.UnitOfWork.SaveFailures[1] = new InvalidOperationException("save");

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.Executor.ExecuteAsync(new SaveOnFailureCommand(), CancellationToken.None));

        Assert.Equal(["B1", "A1"], context.Handler.Compensated);
    }

    [Fact]
    public async Task 保存できた失敗も補償するCommand_保存できた失敗を補償する()
    {
        var failure = new DomainValidationException("ng");
        var context = Create<CompensatingSaveOnFailureCommand>(failure);

        var thrown = await Assert.ThrowsAsync<DomainValidationException>(() => context.Executor.ExecuteAsync(new CompensatingSaveOnFailureCommand(), CancellationToken.None));

        Assert.Same(failure, thrown);
        Assert.Equal(["Save"], context.UnitOfWork.Calls);
        Assert.Equal(["B1", "A1"], context.Handler.Compensated);
    }

    [Fact]
    public async Task 保存できた失敗も補償するトランザクション付きCommand_Commitしてから補償する()
    {
        var context = Create<CompensatingTransactionalSaveOnFailureCommand>(new DomainValidationException("ng"));

        await Assert.ThrowsAsync<DomainValidationException>(() => context.Executor.ExecuteAsync(new CompensatingTransactionalSaveOnFailureCommand(), CancellationToken.None));

        Assert.Equal(["Begin", "Save", "Commit"], context.UnitOfWork.Calls);
        Assert.Equal(["B1", "A1"], context.Handler.Compensated);
    }

    [Fact]
    public async Task 入れ子の実行が失敗した場合は内側で登録した補償だけを呼び出し外側の成功で残りを破棄する()
    {
        var compensation = new CompensationScope();
        var compensated = new List<string>();
        var unitOfWork = new RecordingUnitOfWork();
        var options = Options.Create(new D3FragmentsApplicationOptions());
        var outer = new CompensationBehavior<PlainCommand, int>(compensation, unitOfWork, options, NullLogger<CompensationBehavior<PlainCommand, int>>.Instance);
        var inner = new CompensationBehavior<PlainCommand, int>(compensation, unitOfWork, options, NullLogger<CompensationBehavior<PlainCommand, int>>.Instance);
        Task Record(string name)
        {
            compensated.Add(name);
            return Task.CompletedTask;
        }

        await outer.HandleAsync(new PlainCommand(), async ct =>
        {
            await compensation.StepAsync(_ => Task.CompletedTask, _ => Record("outer"), ct);
            await Assert.ThrowsAsync<DomainFailureException>(() => inner.HandleAsync(new PlainCommand(), async ct2 =>
            {
                await compensation.StepAsync(_ => Task.CompletedTask, _ => Record("inner"), ct2);
                throw new DomainFailureException();
            }, ct));
            return 1;
        }, CancellationToken.None);

        Assert.Equal(["inner"], compensated);
    }

    [Fact]
    public async Task 同じスコープで並行する実行の補償は混ざらない()
    {
        var compensation = new CompensationScope();
        var compensated = new List<string>();
        var behavior = new CompensationBehavior<PlainCommand, int>(
            compensation, new RecordingUnitOfWork(), Options.Create(new D3FragmentsApplicationOptions()), NullLogger<CompensationBehavior<PlainCommand, int>>.Instance);
        var gate = new TaskCompletionSource();
        Task Record(string name)
        {
            compensated.Add(name);
            return Task.CompletedTask;
        }

        // 先に始めた実行が登録した後で待っている間に、後から始めた実行が成功する
        var failing = behavior.HandleAsync(new PlainCommand(), async ct =>
        {
            await compensation.StepAsync(_ => Task.CompletedTask, _ => Record("failing"), ct);
            await gate.Task;
            throw new DomainFailureException();
        }, CancellationToken.None);
        await behavior.HandleAsync(new PlainCommand(), async ct =>
        {
            await compensation.StepAsync(_ => Task.CompletedTask, _ => Record("succeeded"), ct);
            return 1;
        }, CancellationToken.None);
        gate.SetResult();

        await Assert.ThrowsAsync<DomainFailureException>(() => failing);
        Assert.Equal(["failing"], compensated);
    }

    [Fact]
    public async Task リクエストの実行の外でStepAsyncを呼ぶとステップを実行せずに例外をスローする()
    {
        var compensation = new CompensationScope();
        var executed = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => compensation.StepAsync(_ =>
        {
            executed = true;
            return Task.FromResult(1);
        }, (_, _) => Task.CompletedTask, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => compensation.StepAsync(_ =>
        {
            executed = true;
            return Task.CompletedTask;
        }, _ => Task.CompletedTask, CancellationToken.None));

        Assert.False(executed);
    }

    private static CompensationBehavior<PlainCommand, int> CreateBehavior(CompensationScope compensation) =>
        new(compensation, new RecordingUnitOfWork(), Options.Create(new D3FragmentsApplicationOptions()), NullLogger<CompensationBehavior<PlainCommand, int>>.Instance);

    [Fact]
    public async Task ステップが失敗した場合は補償処理を登録しない()
    {
        var stepFailure = new InvalidOperationException("step");
        var compensation = new CompensationScope();
        var compensated = false;

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateBehavior(compensation).HandleAsync(new PlainCommand(), async ct =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                compensation.StepAsync(_ => Task.FromException(stepFailure), _ =>
                {
                    compensated = true;
                    return Task.CompletedTask;
                }, ct));
            return await compensation.StepAsync(_ => Task.FromException<int>(stepFailure), (_, _) =>
            {
                compensated = true;
                return Task.CompletedTask;
            }, ct);
        }, CancellationToken.None));

        Assert.Same(stepFailure, thrown);
        Assert.False(compensated);
    }

    [Fact]
    public async Task ステップには呼び出し元のトークンを渡しステップの結果を返す()
    {
        using var cts = new CancellationTokenSource();
        var compensation = new CompensationScope();
        var tokens = new List<CancellationToken>();

        var result = await CreateBehavior(compensation).HandleAsync(new PlainCommand(), async ct =>
        {
            await compensation.StepAsync(c =>
            {
                tokens.Add(c);
                return Task.CompletedTask;
            }, _ => Task.CompletedTask, ct);
            return await compensation.StepAsync(c =>
            {
                tokens.Add(c);
                return Task.FromResult(42);
            }, (_, _) => Task.CompletedTask, ct);
        }, cts.Token);

        Assert.Equal(42, result);
        Assert.Equal([cts.Token, cts.Token], tokens);
    }

    [Fact]
    public async Task StepAsyncはnullの引数を拒否する()
    {
        var compensation = new CompensationScope();

        await Assert.ThrowsAsync<ArgumentNullException>("step", () => compensation.StepAsync<int>(null!, (_, _) => Task.CompletedTask, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>("compensate", () => compensation.StepAsync(_ => Task.FromResult(1), null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>("step", () => compensation.StepAsync(null!, _ => Task.CompletedTask, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>("compensate", () => compensation.StepAsync(_ => Task.CompletedTask, null!, CancellationToken.None));
    }

    // 別スコープで実行したCommandの補償は、そのスコープのBehaviorが扱う（内側はCommit済みのため、外側の失敗では補償しない）
    public sealed record InnerStepCommand : ICommand<int>;

    public sealed record OuterStepCommand : ICommand<int>;

    public sealed class CompensationLog
    {
        public List<string> Entries { get; } = [];
    }

    public sealed class InnerStepCommandHandler(CompensationScope compensation, CompensationLog log) : IRequestHandler<InnerStepCommand, int>
    {
        public Task<int> HandleAsync(InnerStepCommand request, CancellationToken cancellationToken) =>
            compensation.StepAsync(_ => Task.FromResult(1), (_, _) =>
            {
                log.Entries.Add("inner");
                return Task.CompletedTask;
            }, cancellationToken);
    }

    public sealed class OuterStepCommandHandler(CompensationScope compensation, CompensationLog log, IIsolatedRequestExecutor<InnerStepCommand, int> isolated)
        : IRequestHandler<OuterStepCommand, int>
    {
        public async Task<int> HandleAsync(OuterStepCommand request, CancellationToken cancellationToken)
        {
            await compensation.StepAsync(_ => Task.CompletedTask, _ =>
            {
                log.Entries.Add("outer");
                return Task.CompletedTask;
            }, cancellationToken);
            await isolated.ExecuteAsync(new InnerStepCommand(), cancellationToken);
            throw new DomainFailureException();
        }
    }

    [Fact]
    public async Task 別スコープで実行したCommandの補償は外側の失敗では呼び出さない()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddScoped<IUnitOfWork, RecordingUnitOfWork>();
        services.AddSingleton<CompensationLog>();
        services.AddD3FragmentsApplication([typeof(CompensationBehaviorTests).Assembly]);
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IRequestExecutor<OuterStepCommand, int>>();

        await Assert.ThrowsAsync<DomainFailureException>(() => executor.ExecuteAsync(new OuterStepCommand(), CancellationToken.None));

        Assert.Equal(["outer"], provider.GetRequiredService<CompensationLog>().Entries);
    }
}
