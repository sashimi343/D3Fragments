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
