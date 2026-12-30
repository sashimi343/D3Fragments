# リポジトリとページング

## リポジトリを実装する

リポジトリの実装は `RepositoryBase<TContext, TAggregate>` を継承し、ドメイン層で定義したインターフェースを実装します。
ID の型が `UuidV7` でない場合は、`RepositoryBase<TContext, TAggregate, TId>` を使います。

```csharp
using D3Fragments;
using D3Fragments.EFCore;
using Microsoft.EntityFrameworkCore;

public sealed class BookRepository(LibraryDbContext dbContext)
    : RepositoryBase<LibraryDbContext, Book>(dbContext), IBookRepository
{
    protected override IQueryable<Book> AggregateQuery => Set.Include(b => b.Reservations.OrderBy(r => r.Id));

    public Task<List<Book>> FindExpiredHoldsAsync(DateOnly today, CancellationToken cancellationToken = default) =>
        AggregateQuery
            .Where(b => b.Status == BookStatus.OnHold && b.Reservations.Any(r => r.HoldUntil < today))
            .ToListAsync(cancellationToken);
}
```

基底クラスは `IRepository` の基本操作（`FindAsync`・`Add`・`Delete`・`CountAsync`・`ExistsAsync`）を実装しています。
派生クラスでは `DbContext` プロパティと `Set` プロパティ（集約ルートの `DbSet`）を使えます。

各メソッドは `DbContext` の追跡状態を変えるだけで、保存は行いません。
保存は Unit of Work が行います。
例外は後述の `ExecuteImmediateAsync` と `AddRangeImmediateAsync` だけで、未保存の変更を保存しますが、Commit はしません（リポジトリは変更を確定しません）。

### 集約の読み込み方を定義する

`AggregateQuery` プロパティは子エンティティを含めて集約全体を読み込むクエリです。
既定値は `Set` で、集約ルートだけを読み込みます。
集約に子エンティティがある場合は、`AggregateQuery` をオーバーライドし、`Include` で子エンティティを読み込んでください（[DFR0015](../../analyzers/DFR0015.md)）。

`FindAsync` と `FindOrThrowAsync` は `AggregateQuery` で集約を取得します。
独自の取得メソッドでも `AggregateQuery` を使ってください。そうすれば、集約に子エンティティを追加したときに `AggregateQuery` だけを直せば済みます。

`FindAsync` は、集約がすでに追跡されていても、毎回データベースに問い合わせます。
そのため、`Add` で追加してまだ保存していない集約は見つかりません。
なお、追跡中のエンティティの値は、問い合わせの結果では上書きされません。

### 集約をロックして取得する

同じ集約を使う処理を1つずつ順番に実行したい場合は、リポジトリの取得メソッドで `FindForUpdateAsync` を使います。
条件に合う集約を1件取得し、集約ルートの行をトランザクションが終わるまでロックします。

```csharp
// リポジトリ
public Task<Member?> FindForUpdateAsync(UuidV7 id, CancellationToken cancellationToken) =>
    FindForUpdateAsync(m => m.Id == id, cancellationToken);

// Handler（Command には ITransactionalCommand を実装する）
var member = await members.FindForUpdateAsync(command.MemberId, cancellationToken)
    ?? throw new EntityNotFoundException(nameof(Member));

// 同じ会員の処理はロックを待つため、数えてから追加するまでの間に、別の処理が予約を追加することはない
if (await reservations.CountActiveAsync(member.Id, cancellationToken) >= 5)
{
    throw new DomainException(Error.Validation("予約は5件までです。"));
}

reservations.Add(new Reservation(member.Id, command.BookId));
```

`FindForUpdateAsync` は次のように動きます。

- トランザクションの中でのみ実行できます。トランザクションの外で呼び出すと `InvalidOperationException` をスローします。このメソッドを使う Command には `ITransactionalCommand` を実装してください（[明示的なトランザクション](../04-application/02-pipeline-and-transactions.md#明示的なトランザクション)）。
- 別のトランザクションが同じ集約をロックしている場合は、そのトランザクションが終わるまで待ち、データベースの最新の状態を返します。待っている間に集約が条件に合わなくなった場合は `null` を返します。
- ロックするのは集約ルートの行だけです。子エンティティは `AggregateQuery` で読み込み、行はロックしません。
- 集約は取得する前にロックしてください。`FindAsync` などで取得済みの集約や、一度ロックした集約を同じ `DbContext` でロックしようとすると、`InvalidOperationException` をスローします。取得済みのエンティティの値は、ロックした後の問い合わせの結果では上書きされないためです。
- 条件に合う集約が複数ある場合は、`InvalidOperationException` をスローします。

#### 楽観ロックと使い分ける

集約の同時更新は `Version` による楽観ロックで検出できます（[楽観的同時実行制御](01-dbcontext.md#楽観的同時実行制御)）。
まず楽観ロックを使い、それでは足りない場合に `FindForUpdateAsync` を使ってください。

| 場面 | 方法 |
|---|---|
| 1つの集約を更新する | 楽観ロック。読み直してやり直せばよい Command には [`IRetryOnConflict`](../04-application/02-pipeline-and-transactions.md#競合したらやり直す) を追加する |
| 「予約は1人5件まで」のように、件数を数えてから追加する | `FindForUpdateAsync` で会員などの親になる集約をロックする。新しい行を追加するだけでは競合が起きないため、楽観ロックでは防げない |
| 同じ集約の更新が頻繁に競合し、やり直しが増える | `FindForUpdateAsync` |
| やり直すと外部 API が二重に呼ばれる | `FindForUpdateAsync` でロックしてから外部 API を呼ぶ |

#### ロックを使うときの注意

- 同じ集約を使うすべての処理で `FindForUpdateAsync` を使ってください。`FindAsync` はロックを待たないため、`FindAsync` で取得する処理は順番に実行されません。
- 集約ルートを取得せずに、子エンティティだけを先に取得しないでください。この場合は例外にならず、子エンティティの古い値が残ります。
- 同じスコープで Command を続けて実行すると、前の Command で取得した集約が `DbContext` に残ります。Commit 後のハンドラなどから、同じ集約をロックする Command を実行する場合は、`IIsolatedRequestExecutor` を使ってください（[別のスコープで Command を実行する](../04-application/02-pipeline-and-transactions.md#別のスコープで-command-を実行する)）。
- ロックは Commit かロールバックまで続きます。ロックしてから外部 API を呼ぶと、応答を待つ間も他の処理を待たせます。ロックしている時間を短くしてください。
- 複数の集約をロックする場合は、すべての処理で同じ順番（ID の昇順など）にしてください。順番が違うと、互いのロックを待ち合うデッドロックが起き、データベースが一方の処理を失敗させます。
- PostgreSQL では、ロックした行を外部キーで参照する行を別のトランザクションが追加する場合も、ロックが終わるまで待ちます。
- ロックを待つ時間の上限は、データベースや接続の設定に従います。

#### 対応するデータベース

| データベース | ロックの方法 |
|---|---|
| PostgreSQL | `FOR UPDATE` |
| SQL Server | `WITH (UPDLOCK, ROWLOCK)`。行の本体をロックするため、すべての列を取得する |
| SQLite | ロック句を付けない。SQLite には行ロックがなく、書き込みトランザクションは同時に1つしか実行できない |

PostgreSQL と SQL Server では、複数のテーブルに対応付けた TPC 継承の基底型を集約ルートにすると、行ロックを付けられないため例外になります。

SQLite では、`BeginTransaction(deferred: true)` で開始した遅延トランザクションを使わないでください。
最初の書き込みまで他のトランザクションを待たせないため、`FindForUpdateAsync` を使っても処理が順番に実行されません。
EF Core が既定で開始するトランザクションは、遅延トランザクションではありません。

それ以外のデータベースでは `NotSupportedException` をスローします。
使用する場合は、リポジトリの共通の基底クラスで `AddRowLock` をオーバーライドしてください。
引数は集約ルートの ID を取得する `SELECT` 文です。
ロックした行を返す SQL にしてください。1行も返さない場合、`FindForUpdateAsync` は `null` を返します。

```csharp
protected override string AddRowLock(string selectSql) => selectSql + " FOR UPDATE";
```

> [!WARNING]
> トランザクションの分離レベルは、クエリごとに Commit 済みの最新のデータを読む READ COMMITTED にしてください。
> MySQL の既定の REPEATABLE READ では、ロックした後の読み込みでも、ロックを待つ前の古い値が返ることがあります。

#### 別のテーブルの行をロックする

集約ではないテーブルの行をロックする場合は、`ExecuteImmediateAsync` の中で SQL を実行してください。
`Database.GetDbConnection()` で取得した接続からコマンドを直接実行すると、トランザクションの外でもエラーにならず、ロックがすぐに解放されます（[DFR0020](../../analyzers/DFR0020.md)）。

```csharp
public Task LockUserAsync(Guid userId, CancellationToken cancellationToken) =>
    ExecuteImmediateAsync(
        ct => DbContext.Database.ExecuteSqlAsync($"SELECT 1 FROM users WHERE id = {userId} FOR UPDATE", ct),
        cancellationToken);
```

### 即時の操作を実行する

`ExecuteUpdateAsync`・`ExecuteDeleteAsync`・`Database.ExecuteSqlAsync` など、データベースに即時に実行される操作は、`ExecuteImmediateAsync` に渡すラムダの中で呼び出します（[DFR0020](../../analyzers/DFR0020.md)）。

```csharp
public Task<int> DeleteExpiredAsync(DateOnly today, CancellationToken cancellationToken) =>
    ExecuteImmediateAsync(ct => Set.Where(x => x.HoldUntil < today).ExecuteDeleteAsync(ct), cancellationToken);
```

`ExecuteImmediateAsync` は次のように動きます。

- トランザクションの中でのみ実行できます。トランザクションの外で呼び出すと `InvalidOperationException` をスローします。この操作を使う Command には `ITransactionalCommand` を実装してください（[明示的なトランザクション](../04-application/02-pipeline-and-transactions.md#明示的なトランザクション)）。
- 操作の前に、追跡中の未保存の変更を保存します。`UpdatedAt`・`Version` の更新と、楽観ロックの競合の `ConcurrencyConflictOccurredException` への変換は、通常の保存と同じです。保存した変更は、Command が失敗した場合にトランザクションとともにロールバックされます。ただし `ISaveChangesOnFailure` の Command では、Handler が `DomainException` をスローした後の保存が成功すると、この保存で書き込んだ内容も Commit されます。
- この保存では Commit 前のドメインイベントハンドラは呼ばれません。記録されたイベントは、Command の終了時の保存で配信されます。

以下の点に注意してください。

- 操作の結果は、追跡中のエンティティには反映されません。
- 集約のテーブルに対する `ExecuteUpdate` では、`UpdatedAt`・`Version` は更新されません。必要であれば、`SetProperty` で自分で設定してください。
- 途中の保存の後で同じ集約をもう一度変更すると、1つの Command で `Version` が2回加算されます。
- `TransactionalTestBase` の中ではテスト用のトランザクションが開始済みのため、`ExecuteImmediateAsync` を呼び出せます。`ExecuteAsync` で実行した `ITransactionalCommand` が失敗すると、即時の操作で書き込んだ内容も実行前の状態に戻ります。`ISaveChangesOnFailure` でもある場合に `DomainException` の後の保存が成功したときは、戻りません（[テスト](../50-testing.md#handler-のテスト)）。

### 大量の集約を追加する

`Add` で追加した集約は、Command が終わるまで変更追跡に残ります。
そのため、1つの Command で追加する集約が多いほど、メモリの使用量が増えます。
大量の集約を追加する場合は、ページ単位に分けて `AddRangeImmediateAsync` で追加してください。
このメソッドは渡された集約をその場で保存し、変更追跡から外します。

```csharp
// リポジトリ
public Task AddPageAsync(IReadOnlyCollection<Notification> notifications, CancellationToken cancellationToken) =>
    AddRangeImmediateAsync(notifications, cancellationToken);

// Handler（Command には ITransactionalCommand を実装する）
foreach (var page in userIds.Chunk(500))
{
    await notifications.AddPageAsync([.. page.Select(id => new Notification(id, command.Message))], cancellationToken);
}
```

`AddRangeImmediateAsync` は次のように動きます。

- `ExecuteImmediateAsync` と同じく、トランザクションの中でのみ実行できます。保存した集約は `ExecuteImmediateAsync` の操作の前に保存した変更と同じ条件でロールバックされます。
- 追加した集約の子エンティティも保存し、変更追跡から外します。保存に失敗した場合も、渡した集約は変更追跡に残りません。
- それ以外の追跡中のエンティティは追跡されたまま残ります。未保存の変更があれば、集約と一緒に保存します。
- ドメインイベントを持つ集約や、すでに追跡されている集約が含まれていると、`ArgumentException` をスローします。この場合は1件も追加しません。ドメインイベントを配信する必要がある集約は、`Add` で追加してください。
- 同じ ID の別のインスタンスを渡すか、同じ ID の別のインスタンスがすでに追跡されていると、`InvalidOperationException` をスローします。この場合は同じ `DbContext` での以降の操作が失敗するため、例外を捕捉して処理を続けないでください。商品コードなど、自動採番ではない値を ID にする場合は、重複を除いてから渡してください。

呼び出した後に、渡した集約のインスタンスを変更しても保存されません。
変更する場合は、`FindAsync` などで取得し直してください。

### 実装するときの注意

- 子エンティティを読み込む：既定の `AggregateQuery` は子エンティティを読み込みません。集約に子エンティティがある場合は、`AggregateQuery` をオーバーライドして `Include` で読み込んでください（[DFR0015](../../analyzers/DFR0015.md)）。
- 変更追跡を無効にしない：`AsNoTracking()` で取得した集約は変更が追跡されないため、変更してもエラーにならずに失われます（[DFR0014](../../analyzers/DFR0014.md)）。
- `Update`・`Attach` を呼ばない：ID が採番済みのエンティティが既存の行として扱われ、子エンティティが正しく保存されないことがあります（[DFR0013](../../analyzers/DFR0013.md)）。
- 集約を `Remove`・`RemoveRange` で直接削除しない：集約の削除ルールが確認されません。`DeletionToken` を `Delete` に渡してください（[DFR0021](../../analyzers/DFR0021.md)）。
- 即時の操作は `ExecuteImmediateAsync` の中で実行する：そうしないと未保存の変更より先に実行され、トランザクションの外ではその場で確定します（[DFR0020](../../analyzers/DFR0020.md)）。

## ページング

`ToPagedListAsync` は、クエリの1ページ分を取得して `Pager<T>` で返します。

```csharp
public Task<Pager<Book>> ListAsync(int pageNo, int pageSize, BookStatus? bookStatus = null, CancellationToken cancellationToken = default)
{
    var query = AggregateQuery;
    if (bookStatus.HasValue)
    {
        query = query.Where(b => b.Status == bookStatus.Value);
    }

    return query.OrderBy(b => b.Id).ToPagedListAsync(pageNo, pageSize, cancellationToken);
}
```

- ページ番号は1から始まります（`IPager.StartPageNo`）。
- DB に問い合わせる前に、ページ番号とページサイズを検証します。不正な場合は `DomainValidationException` をスローします。
- ページサイズの上限は既定で 200（`PagingExtensions.DefaultMaxPageSize`）です。`maxPageSize` 引数で変えられます。
- 最終ページより後のページ番号を指定すると、エラーではなく空のページを返します。データが0件の場合も同じです。返す `Pager<T>` の `PageNo` は指定したページ番号です。
- 並び順は呼び出し側で `OrderBy` を指定してください。ページ間で並びが変わらないように、一意なキーを並び順に含めます。

`Pager<T>` は、そのページのデータ（`Items`）と、全件数・全ページ数・前後のページ番号などを持ちます。

```csharp
Pager<Book> page = await books.ListAsync(pageNo: 2, pageSize: 20, cancellationToken: cancellationToken);
// page.Items、page.TotalCount、page.TotalPages、page.HasNextPage など
```

## 関連する API

- <xref:D3Fragments.EFCore.RepositoryBase`2>
- <xref:D3Fragments.EFCore.RepositoryBase`3>
- @D3Fragments.EFCore.PagingExtensions
- <xref:D3Fragments.Pager`1>
- @D3Fragments.IPager
