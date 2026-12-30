# Pipeline とトランザクション

`IRequestExecutor` は、Handler を Pipeline Behavior で包んで実行します。
Pipeline Behavior は、変更の保存やトランザクションなど、すべてのリクエストに共通する処理を受け持ちます。

## 標準の Pipeline Behavior

`AddD3FragmentsApplication` は、次の4つの Pipeline Behavior を登録します。

| Behavior | `Order` | 処理 |
|---|---:|---|
| `RetryOnConflictBehavior` | 100 | `IRetryOnConflict` の Command について、保存時に競合したらやり直す |
| `CompensationBehavior` | 150 | Command が失敗したら、`CompensationScope` で登録した補償処理を登録の逆順に呼び出す |
| `TransactionBehavior` | 200 | `ITransactionalCommand` の Command について、Handler の実行全体を明示的な DB トランザクションで囲む |
| `UnitOfWorkBehavior` | 300 | Query 以外のリクエストについて、Handler が正常に終わったら変更を保存する。例外がスローされたら変更を破棄する（`ISaveChangesOnFailure` の場合を除く） |

`Order` が小さい Behavior ほど外側で動きます。
そのため、`TransactionBehavior` を使う Command では、`UnitOfWorkBehavior` の保存もトランザクションに含まれます。
`RetryOnConflictBehavior` はトランザクションの外側で動くため、トランザクションごとやり直せます。
`CompensationBehavior` はトランザクションの外側で動くため、Commit の失敗でも補償処理を呼び出せます。また、`RetryOnConflictBehavior` の内側で動くため、やり直す前に補償処理を呼び出せます。

`AddD3FragmentsEFCore` は、これらより外側（`Order` は 50）で動く Behavior も登録します。
この Behavior は再試行する execution strategy を設定したアプリで、`ITransactionalCommand` の Command を実行できるようにします（[一時的な障害でやり直す](#一時的な障害でやり直す)）。

## 変更の保存

`UnitOfWorkBehavior` は、Handler が正常に終わった後に `IUnitOfWork.SaveChangesAsync` を1回呼びます。
Handler が例外をスローした場合や処理がキャンセルされた場合は、保存せずに変更を破棄し、例外をそのまま再スローします。
保存そのものが失敗した場合も、変更を破棄して、保存で起きた例外をスローします。
Handler が失敗の `Result` を返した場合は、正常に終わったものとして保存します。
失敗しても変更を残したい Command は、[失敗しても変更を保存する](#失敗しても変更を保存する) の方法で型に宣言できます。

呼び出し元の `CancellationToken` は Handler には渡しますが、保存には渡しません。
Handler が正常に終わった時点で業務上の結果は確定しているため、その後で呼び出し元がキャンセルしても（クライアントが切断しても）保存は中断されません。
たとえば Handler が外部 API を更新した後で保存だけが取り消されると、外部と DB の状態が食い違います。
Commit 前のドメインイベントハンドラも保存の一部として呼ばれるため、`CancellationToken.None` を受け取ります。

多くの Command はこの1回の保存で十分です。
`SaveChangesAsync` は、それだけで1つのトランザクションとして実行されるためです。

## 明示的なトランザクション

Handler の実行前からトランザクションを開始したい場合（行ロックを取る場合など）は、Command に `ITransactionalCommand` を追加します。

```csharp
// 座席を行ロックしてから予約する
public sealed record ReserveSeatCommand(UuidV7 SeatId, UuidV7 MemberId)
    : ICommand<UuidV7>, ITransactionalCommand;
```

`TransactionBehavior` は、Pipeline の残りの処理を `IUnitOfWork.ExecuteInTransactionAsync` の中で実行します。
例外がスローされなければ Commit し、スローされれば Rollback します。ただし `ISaveChangesOnFailure` の Command で、`DomainException` の後の保存が成功した場合は Commit します（[失敗しても変更を保存する](#失敗しても変更を保存する)）。
保存と同じく、Commit も呼び出し元のキャンセルでは中断されません。

リポジトリの `ExecuteImmediateAsync`（`ExecuteUpdate`・`ExecuteDelete`・`ExecuteSql*` などの即時の操作）を使う Command にも、`ITransactionalCommand` が必要です（[即時の操作を実行する](../05-efcore/02-repositories.md#即時の操作を実行する)）。
大量の集約を追加する `AddRangeImmediateAsync` を使う Command も同じです（[大量の集約を追加する](../05-efcore/02-repositories.md#大量の集約を追加する)）。
集約をロックして取得する `FindForUpdateAsync` を使う Command にも必要です（[集約をロックして取得する](../05-efcore/02-repositories.md#集約をロックして取得する)）。

## 失敗しても変更を保存する

Handler が失敗しても、それまでの変更を残したい場合があります。
たとえば、確認コードを間違えた回数を数えて、上限を超えたらロックする場合です。
間違えた回数を保存しないと、何度でも試せてしまいます。
このような Command には `ISaveChangesOnFailure` を追加します。

```csharp
public sealed record VerifyEmailCodeCommand(UuidV7 AccountId, string Code)
    : ICommand, ISaveChangesOnFailure;

public sealed class VerifyEmailCodeCommandHandler(IAccountRepository accounts)
    : IRequestHandler<VerifyEmailCodeCommand>
{
    public async Task HandleAsync(VerifyEmailCodeCommand request, CancellationToken cancellationToken)
    {
        Account account = await accounts.FindOrThrowAsync(request.AccountId, cancellationToken);
        // コードが違う場合は、間違えた回数を増やしてから DomainException をスローする
        account.VerifyEmailCode(request.Code);
    }
}
```

`ISaveChangesOnFailure` の Command は次のように動きます。

- Handler が `DomainException` をスローした場合は、変更を保存してから、同じ例外を再スローします。呼び出し元には失敗として伝わり、`TryExecuteAsync` で実行した場合は失敗の `Result` が返ります
- `DomainException` 以外の例外（予期しない障害）がスローされた場合は、通常どおり変更を破棄します
- `ITransactionalCommand` でもある場合は、変更を保存してトランザクションを Commit してから、例外を再スローします
- 保存そのものが失敗した場合（競合や、Commit 前のドメインイベントハンドラの例外）は、変更を破棄し、保存で起きた例外をスローします。`ITransactionalCommand` の場合はトランザクションを Rollback します。Handler がスローした `DomainException` は呼び出し元に届きません
- 保存した変更のドメインイベントは、Handler が成功した場合と同じように配信されます

例外をスローする前に行った変更は、すべて保存されます。
失敗したときに残したくない変更は、失敗かどうかを判定してから行ってください。

## 競合したらやり直す

同じ集約を同時に更新すると、後から保存した方が楽観ロックの競合で失敗します（[楽観的同時実行制御](../05-efcore/01-dbcontext.md#楽観的同時実行制御)）。
ログインの失敗回数の記録のように、最新の状態を読み直してやり直せばよい Command には `IRetryOnConflict` を追加します。

```csharp
// 同じ会員へのポイントの加算が同時に起きても、最新のポイントを読み直して加算し直す
public sealed record AddPointsCommand(UuidV7 MemberId, int Points)
    : ICommand, IRetryOnConflict;
```

`IRetryOnConflict` の Command は次のように動きます。

- 保存時の競合で `ConcurrencyConflictOccurredException` がスローされると、変更を破棄し、Pipeline の残り（トランザクション、Handler、保存）をもう一度実行します。Handler は集約をデータベースから読み直します
- やり直すたびに警告ログを出力します
- 待ち時間を空けずに、すぐやり直します
- 最大回数（既定値は3回）までやり直しても競合する場合は、最後の `ConcurrencyConflictOccurredException` をそのままスローします
- やり直すのは、Unit of Work が保存時に検出した競合だけです。アプリケーションが明示的にスローした `ConflictOccurredException` や、その他の例外ではやり直しません
- `ISaveChangesOnFailure` でもある場合は、失敗時の保存で競合したときもやり直します。Handler がスローした `ConcurrencyConflictOccurredException`（別のスコープで実行した Command から伝わったものなど）は、変更を保存した後のため、やり直しません

> [!WARNING]
> やり直すと、Handler と Commit 前のドメインイベントハンドラも、もう一度実行されます。
> Handler が外部 API（メールの送信、決済など）を呼ぶ Command に `IRetryOnConflict` を追加すると、やり直すたびに外部 API も呼ばれます。
> 外部 API の呼び出しは、[外部の副作用を補償する](#外部の副作用を補償する) の方法で補償処理と組にして、失敗した試行での更新を取り消してください。
> Commit に成功したときだけ行えばよい処理（メールの送信など）は、Commit 後のドメインイベントハンドラで行ってください。Commit 後のハンドラは Commit に成功した1回だけ呼ばれます。

Handler のインスタンスと Scoped のサービスは、やり直しても同じものが使われます。
Handler やサービスがフィールドに状態を持つ場合は、前の実行での状態が残ったままやり直します。

`IUnitOfWork` を独自に実装する場合は、保存時の競合で `ConcurrencyConflictOccurredException` をスローしてください。
`ConflictOccurredException` をスローしても、やり直しは行われません。

やり直しの最大回数とログのイベント ID は、`D3FragmentsApplicationOptions` で変えられます。

| プロパティ | 既定値 | 内容 |
|---|---|---|
| `MaxConflictRetryCount` | 3 | 最初の実行を含まない、やり直しの最大回数。0 にするとやり直さない |
| `ConflictRetriedEventId` | 1003 | やり直すときに出力する警告ログのイベント ID |

```csharp
builder.Services.AddD3FragmentsApplication(
    [typeof(AddPointsCommand).Assembly],
    options => options.MaxConflictRetryCount = 5);
```

## 一時的な障害でやり直す

接続断などの一時的な障害を検出する方法は DBMS によって違います。
そのため、一時的な障害でのやり直しは EF Core の execution strategy で設定します。
たとえば PostgreSQL（Npgsql）では、`EnableRetryOnFailure` を指定します。

```csharp
builder.Services.AddD3FragmentsEFCore<AppDbContext>(
    [typeof(Order).Assembly],
    db => db.UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure()));
```

再試行する execution strategy を設定すると、Command は次のようにやり直されます。

- `ITransactionalCommand` でない Command では、EF Core がクエリと `SaveChangesAsync` をそれぞれ単独でやり直します。Handler はやり直しません
- `ITransactionalCommand` の Command では、Pipeline 全体を execution strategy の中で実行します。一時的な障害が起きると、変更を破棄し、補償処理を呼び出してから、トランザクションの開始から Commit まで（Handler と保存を含む）をやり直します
- やり直しの回数、待ち時間、ログは execution strategy の設定に従います
- `IRetryOnConflict` でもある場合、競合したときのやり直しは、一時的な障害でやり直した試行ごとに、改めて最大回数まで行います。そのため、Handler は最大で「(execution strategy のやり直し回数 + 1) × (`MaxConflictRetryCount` + 1)」回実行されます
- `IUnitOfWork` を独自の実装に置き換えた場合は、`ITransactionalCommand` の Command を execution strategy の中で実行しません

再試行する execution strategy を設定しない場合（既定）は、動作は変わりません。

> [!WARNING]
> やり直すと、Handler と Commit 前のドメインイベントハンドラも、もう一度実行されます。
> Handler が外部 API を呼ぶ場合は、やり直すたびに外部 API も呼ばれます。
> [外部の副作用を補償する](#外部の副作用を補償する) の方法で、外部 API の呼び出しを補償処理と組にしてください。
> `IIsolatedRequestExecutor` で実行した Command も、やり直すたびに改めて実行され、Commit されます。
> 内側の Command は Commit 済みのため、補償処理では取り消せません。
> 内側の Command は、冪等キーで処理済みかどうかを確かめるなどして、何度実行されても結果が変わらないようにしてください（[別のスコープで Command を実行する](#別のスコープで-command-を実行する)）。

> [!WARNING]
> Commit の途中で接続が切れると、Commit が成功したかどうかが分かりません。
> execution strategy は失敗したものとしてやり直すため、Commit が成功していた場合は、同じ変更が二重に保存されることがあります。
> やり直しでは Handler から実行し直すため、集約に自動で付く ID（`UuidV7`）は試行ごとに変わり、一意制約では二重の保存を検出できません。
> 二重に保存されると困る Command は、呼び出し元が決めた ID（冪等キー）を Command に含め、処理済みかどうかを Handler で確かめてください。
> ほかの対処方法は、EF Core のドキュメントの [Transaction commit failure and the idempotency issue](https://learn.microsoft.com/ef/core/miscellaneous/connection-resiliency#transaction-commit-failure-and-the-idempotency-issue) を参照してください。

> [!WARNING]
> `ITransactionalCommand` の Command の実行中に別の Command を実行すると、内側の Command は単独ではやり直されません。EF Core の execution strategy は、入れ子になると内側ではやり直さないためです。
>
> - Handler や Commit 前のドメインイベントハンドラから実行した場合は、内側で起きた一時的な障害の例外が外側まで伝わると、外側の Command 全体をやり直します。途中で例外を catch して処理を続けると、やり直しは行われません
> - Commit 後のドメインイベントハンドラから実行した場合は、外側の Command もやり直しません。ハンドラの例外はログに出力され、呼び出し元に伝わらないためです
>
> `IDomainEventDispatchStrategy` を独自に実装する場合は、`DispatchAfterCommitAsync` から例外をスローしないでください。
> 一時的な障害の例外をスローすると、Commit 済みの Command がもう一度実行され、変更が二重に適用されることがあります。

## 外部の副作用を補償する

Handler が外部 API（決済サービスなど）を更新した後で、Command が失敗することがあります。
DB の変更はロールバックで元に戻りますが、外部 API の更新は戻りません。
このような外部 API の呼び出しは、`CompensationScope` の `StepAsync` を使って、更新を取り消す処理（補償処理）と組にして実行します。

```csharp
public sealed record ChangePlanCommand(UuidV7 SubscriptionId, string Plan)
    : ICommand, ITransactionalCommand;

public sealed class ChangePlanCommandHandler(
    ISubscriptionRepository subscriptions,
    IPaymentGateway paymentGateway,
    CompensationScope compensation)
    : IRequestHandler<ChangePlanCommand>
{
    public async Task HandleAsync(ChangePlanCommand request, CancellationToken cancellationToken)
    {
        Subscription subscription = await subscriptions.FindOrThrowAsync(request.SubscriptionId, cancellationToken);

        // 決済サービスのプランを変更する。Command が失敗したら、変更前のプランに戻す
        await compensation.StepAsync(
            ct => paymentGateway.ChangePlanAsync(subscription.ExternalId, request.Plan, ct),
            (previous, ct) => paymentGateway.ChangePlanAsync(subscription.ExternalId, previous, ct),
            cancellationToken);

        subscription.ChangePlan(request.Plan);
    }
}
```

`CompensationScope` は `AddD3FragmentsApplication` が Scoped で登録するため、Handler のコンストラクタで受け取れます。
`StepAsync` は次のように動きます。

- 第1引数のステップを実行し、成功したら第2引数の補償処理を登録します。戻り値はステップの結果です
- 補償処理はステップの結果（外部 API で作成したデータの ID など）を受け取ります
- ステップが例外をスローした場合は、補償処理を登録しません
- ステップが結果を返さない場合は、補償処理も結果を受け取らないオーバーロードを使います
- `IRequestExecutor` によるリクエストの実行の外で呼び出すと、ステップを実行せずに `InvalidOperationException` をスローします

登録した補償処理は、`CompensationBehavior` が次のように呼び出します。

- Handler の例外、保存の失敗、Commit の失敗のどれかで Command が失敗すると、補償処理を登録の逆順に呼び出してから、元の例外をそのまま再スローします
- Command が成功した場合は呼び出しません。Commit 後のドメインイベントハンドラが失敗した場合も呼び出しません
- 補償処理には `CancellationToken.None` を渡します。呼び出し元がキャンセルしても、補償は中断されません
- 補償処理が例外をスローした場合は、エラーログを出力して残りの補償処理を続けます。呼び出し元には元の例外が伝わります
- `IRetryOnConflict` の Command では、やり直す前に、失敗した試行で登録した補償処理を呼び出します。やり直した試行では、ステップがもう一度実行されます
- `IIsolatedRequestExecutor` で実行した Command で登録した補償処理は、その Command が失敗したときだけ呼び出します。呼び出し元の Command が失敗しても呼び出しません。内側の Command は別のトランザクションで Commit 済みのためです

`ISaveChangesOnFailure` の Command で、`DomainException` の後の保存（Commit）が成功した場合は、補償処理を呼び出しません。変更が Commit 済みのためです。
失敗を DB に記録しつつ、外部 API の更新は取り消したい場合は、`ISaveChangesOnFailure` の代わりに `ICompensateOnSavedFailure` を追加します。
`ICompensateOnSavedFailure` は `ISaveChangesOnFailure` を継承しているため、変更は `ISaveChangesOnFailure` と同じように保存されます。

```csharp
public sealed record ChargeCommand(UuidV7 OrderId)
    : ICommand, ITransactionalCommand, ICompensateOnSavedFailure;
```

> [!WARNING]
> 補償処理はメモリ上にだけ保持します。次の場合は補償されず、外部 API の更新が残ります。
>
> - 補償処理自体が失敗した場合
> - 補償処理を呼び出す前に、プロセスが異常終了した場合
> - 外部 API が更新を終えた後で、ステップが例外をスローした場合（応答のタイムアウトなど）。補償処理は登録されません。`IRetryOnConflict` でやり直すと、外部 API が二重に更新されることもあります
>
> 外部 API が冪等キー（同じ要求を二重に処理しないためのキー）に対応していれば、それを使ってください。
> このような不整合を後から検知する必要がある場合は、[別のスコープで Command を実行する](#別のスコープで-command-を実行する) の方法で、外部 API を呼ぶ前に試行記録を確定させてください。

補償処理の失敗を出力するログのイベント ID は、`D3FragmentsApplicationOptions` で変えられます。

| プロパティ | 既定値 | 内容 |
|---|---|---|
| `CompensationFailedEventId` | 1004 | 補償処理が例外をスローしたときに出力するエラーログのイベント ID |

## 別のスコープで Command を実行する

1回の `IRequestExecutor` の呼び出しが、1つの保存の単位です。
Handler が例外をスローすると、その Command の変更はすべて破棄されます。
次のような処理は、`IIsolatedRequestExecutor<TRequest, TResponse>` を使って、呼び出し元とは別のスコープで実行します。

- 本体より前に、別のトランザクションで確定させたい前処理
- 本体が失敗しても残したい記録（外部 API の呼び出しの試行記録など）

`IIsolatedRequestExecutor` は、新しい DI スコープを作り、そのスコープの `IRequestExecutor` でリクエストを実行します。
`DbContext`・`IUnitOfWork` が呼び出し元とは別のインスタンスになるため、呼び出し元とは独立して保存・Commit されます。
Pipeline Behavior とドメインイベントの配信は、通常の実行と同じに動きます。
`IRequestExecutor` を継承しているため、`TryExecuteAsync` もそのまま使えます。

```csharp
public sealed class ChangePlanCommandHandler(
    IIsolatedRequestExecutor<StartPaymentAttemptCommand, UuidV7> startAttempt,
    IPaymentAttemptRepository attempts,
    IPaymentGateway paymentGateway)
    : IRequestHandler<ChangePlanCommand, Result>
{
    public async Task<Result> HandleAsync(ChangePlanCommand request, CancellationToken cancellationToken)
    {
        // 外部 API を呼ぶ前に、試行記録を確定させる。この後で本体が失敗しても残る
        UuidV7 attemptId = await startAttempt.ExecuteAsync(new StartPaymentAttemptCommand(request.SubscriptionId), cancellationToken);

        await paymentGateway.ChangePlanAsync(request.SubscriptionId, request.Plan, cancellationToken);

        // 本体の変更と同じトランザクションで、試行を完了にする
        PaymentAttempt attempt = await attempts.FindOrThrowAsync(attemptId, cancellationToken);
        attempt.Complete();
        // 本体の変更
        return Result.Success();
    }
}
```

この例では、本体の保存や Commit が失敗すると、試行記録は未完了のまま残ります。
未完了のまま残った試行記録を検知すれば、外部 API と DB の不整合に気付けます。
外部 API の更新を取り消すだけなら、[外部の副作用を補償する](#外部の副作用を補償する) の方法で足ります。試行記録は、補償できなかった不整合に気付くために使います。

別のスコープで実行するときは、次の点に注意してください。

- Command の Handler・Commit 前のドメインイベントハンドラから、Command を `IRequestExecutor` で実行しないでください（[DFR0018](../../analyzers/DFR0018.md)）。`DbContext` を共有するため、内側の Command の保存が、呼び出し元のまだ保存していない変更まで保存してしまいます。Commit 後のハンドラは Commit が済んでいるため、`IRequestExecutor` で実行できます
- Query の Handler からは、Command を実行しないでください（[DFR0019](../../analyzers/DFR0019.md)）
- 内側の Command からは、呼び出し元がまだ Commit していない行は見えません。それらの行への外部キーを持つ行を登録すると、制約違反になるか、ロックの解放を待ち続けます
- 呼び出し元のトランザクションがロックしている行を内側の Command が更新すると、内側の Command は待ち続けます（呼び出し元は内側の完了を待つため、処理が進みません）。ライブラリでは検出できません
- Scoped のサービスが持つ状態（キャッシュなど）は、新しいスコープに引き継がれません。`IHttpContextAccessor` は新しいスコープでも同じ `HttpContext` を返します
- 1回のリクエストで DB の接続を2本使います。接続プールの上限に注意してください
- Handler の単体テストでは、`IIsolatedRequestExecutor` をスパイに差し替えて、呼ばれたこととリクエストの内容を確認します。`TransactionalTestBase` の `DbContext` とは別の接続で実行され、テストのロールバックの対象にならないためです

## 独自の Pipeline Behavior を追加する

ロギングなどの共通処理は `IPipelineBehavior<TRequest, TResponse>` を実装して追加します。

```csharp
public sealed class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public int Order => 10;

    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        logger.LogInformation("Executing {Request}", typeof(TRequest).Name);
        var response = await next(cancellationToken);
        logger.LogInformation("Executed {Request}", typeof(TRequest).Name);
        return response;
    }
}
```

```csharp
builder.Services.AddScoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
```

実行順序は DI の登録順ではなく、`Order` の値で決まります。
上の例では `Order` が 10 なので、標準の Behavior より外側で動きます。

同じリクエストに適用される Behavior の間で `Order` が重複していると、リクエストの実行時に `InvalidOperationException` がスローされ、Behavior も Handler も実行されません。
同じ Behavior を2回登録した場合も重複になります。
標準の Behavior は 50（`AddD3FragmentsEFCore` が登録する Behavior）、100、150、200、300 を使うため、独自の Behavior では別の値を使ってください。

`Order` を 100 から 200 の間にすると、`RetryOnConflictBehavior` の内側で動くため、やり直すたびに実行されます。
再試行する execution strategy を設定した場合は、`ITransactionalCommand` の Command では、`Order` が 50 より大きい Behavior は一時的な障害でやり直すたびにも実行されます（[一時的な障害でやり直す](#一時的な障害でやり直す)）。

`next` を呼ぶと、Pipeline の次の処理（次の Behavior か Handler）が実行されます。

リクエストが Command かどうかで処理を分ける場合は、`request is IBaseCommand` で判定します。
`ICommand` は応答の無い Command だけが実装するため、応答のある Command（`ICommand<TResponse>`）は `request is ICommand` に一致しません。

## 関連する API

- <xref:D3Fragments.Application.IPipelineBehavior`2>
- <xref:D3Fragments.Application.UnitOfWorkBehavior`2>
- <xref:D3Fragments.Application.TransactionBehavior`2>
- <xref:D3Fragments.Application.RetryOnConflictBehavior`2>
- <xref:D3Fragments.Application.CompensationBehavior`2>
- @D3Fragments.Application.CompensationScope
- @D3Fragments.Application.ITransactionalCommand
- @D3Fragments.Application.ISaveChangesOnFailure
- @D3Fragments.Application.IRetryOnConflict
- @D3Fragments.Application.ICompensateOnSavedFailure
- @D3Fragments.ConcurrencyConflictOccurredException
- @D3Fragments.Application.D3FragmentsApplicationOptions
- @D3Fragments.Application.IBaseCommand
- @D3Fragments.Application.IUnitOfWork
- <xref:D3Fragments.Application.IIsolatedRequestExecutor`2>
