# エラー応答

D3Fragments はドメインのエラーを [Problem Details](https://www.rfc-editor.org/rfc/rfc9457)（RFC 9457）形式の応答に変換します。
変換するのは、次の2つです。

- Handler などがスローした `DomainException`
- 失敗した `Result` / `Result<T>`

## DomainException を変換する

`AddD3FragmentsAspNetCore` を呼び、`app.UseExceptionHandler()` を有効にすると、API のエンドポイントの外へスローされた `DomainException` がエラー応答に変換されます。
Razor Pages などの画面でスローされた `DomainException` は変換されません（[変換の対象になるエンドポイント](#変換の対象になるエンドポイント) を参照）。
エンドポイントでは、例外を捕まえる必要はありません。

```csharp
app.MapGet("/books/{id}", (UuidV7 id, IRequestExecutor<GetBookQuery, BookDto> executor, CancellationToken cancellationToken) =>
    executor.ExecuteAsync(new GetBookQuery(id), cancellationToken));
```

Handler が `EntityNotFoundException` をスローすると、次のような応答になります。

```http
HTTP/1.1 404 Not Found
Content-Type: application/problem+json

{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.5",
  "title": "NotFound",
  "status": 404,
  "detail": "指定されたBookが見つかりません。（ID: 0193b2c4-7a1e-7c3d-9f2a-5b6c7d8e9f01）",
  "traceId": "00-..."
}
```

| 項目 | 内容 |
|---|---|
| `status` | 先頭のエラーの `ErrorType` に対応する HTTP ステータスコード |
| `title` | 先頭のエラーの `ErrorType` の名前 |
| `detail` | すべてのエラーのメッセージを改行でつないだもの |
| `errorCode` | エラーコード（`DomainException.ErrorCode`）。エラーコードがない場合は出力しない |

`IProblemDetailsService` を通して書き出すため、`AddProblemDetails` の `CustomizeProblemDetails` で項目を追加することもできます。

## 変換の対象になるエンドポイント

`DomainException` を変換するかどうかは、例外がスローされたエンドポイントの種類で決まります。
API と画面が同居するアプリケーションでも、設定を追加する必要はありません。

| 例外がスローされた場所 | 動作 |
|---|---|
| `[ApiController]` を付けたコントローラ | 変換する |
| ラムダ式やメソッドで定義した Minimal API | 変換する |
| `[ApiController]` を付けていないコントローラ | リクエストの `Accept` ヘッダーに `text/html` があれば変換せず、なければ変換する |
| Razor Pages、Blazor の静的 SSR、エンドポイントが決まる前のミドルウェアなど | 変換しない |

ルーティングでエンドポイントが決まった後のミドルウェアでスローされた例外は、そのエンドポイントの種類に応じて変換されます。

変換しない例外は ASP.NET Core の標準の例外処理に任せます。
`app.UseExceptionHandler("/Error")` のようにパスを指定すると、画面でスローされた `DomainException` に対してはエラーページが表示されます。
このときのステータスコードは `ErrorType` によらず 500 です。
パスを指定しない場合は 500 応答になり、エラーの内容は含まれません。
入力フォームと一緒にエラーを表示する方法は、[Razor Pages](02-razor-pages.md) を参照してください。

`[ApiController]` を付けていないコントローラは、画面用か API 用かを区別できません。
そのため、ブラウザで画面を開くときに送られる `text/html` の有無で判断します。
API のコントローラには `[ApiController]` を付けることをおすすめします。
ただし、付けるとほかの動作も変わるため、既存のコントローラに付ける場合は注意してください。たとえば、属性ルーティングが必須になり、入力エラーには自動で 400 が返ります。

> [!NOTE]
> Minimal API には、次の例外があります。
>
> - `HttpContext` だけを受け取って `Task` を返すハンドラ（`RequestDelegate`）でスローされた例外は変換されません。
> - `RazorComponentResult` で画面を返すハンドラでスローされた例外は、API と同じように変換されます。

> [!IMPORTANT]
> v0.5 以前は、スローされた場所によらず、すべての `DomainException` を変換していました。
> v0.6 以降に更新すると、上の表で変換しない場所からの応答は、404 や 409 などのエラー応答から標準の例外処理の結果（既定では 500）に変わります。
> ログも、D3Fragments が出力する Information ではなく、ASP.NET Core が出力する Error になります。

## Result を変換する

Minimal API では `ToHttpResult` で `Result` を `IResult` に変換できます。

| メソッド | 成功時の応答 |
|---|---|
| `Result.ToHttpResult()` | 204 No Content |
| `Result<T>.ToHttpResult()` | 200 OK（値を本文に含める） |
| `Result<T>.ToHttpResult(onSuccess)` | `onSuccess` が返した応答 |

失敗時は `DomainException` と同じ形式のエラー応答になります。
`errorCode` には、先頭のエラーの `Error.Code` が入ります。

```csharp
app.MapPost("/books", async (RegisterBookRequest body, IRequestExecutor<RegisterBookCommand, Book> executor, CancellationToken cancellationToken) =>
{
    Result<Book> result = await executor.TryExecuteAsync(body.ToCommand(), cancellationToken);
    return result.ToHttpResult(book => TypedResults.Created($"/books/{book.Id}", BookDto.From(book)));
});
```

## ステータスコードとエラーコードを変える

`AddD3FragmentsAspNetCore` に渡すデリゲートで、`DomainProblemDetailsOptions` を設定します。

```csharp
builder.Services.AddD3FragmentsAspNetCore(options =>
{
    // InvalidState を 409 ではなく 422 にする
    options.StatusCodeMap[ErrorType.InvalidState] = StatusCodes.Status422UnprocessableEntity;

    // エラーコードを出力する項目名を変える
    options.ErrorCodeKey = "code";
});
```

| プロパティ | 内容 | 既定値 |
|---|---|---|
| `StatusCodeMap` | `ErrorType` から HTTP ステータスコードへの対応表。対応表にない `ErrorType` は 400 になる | [Result とエラー](../03-domain/04-result-and-errors.md) の表を参照 |
| `ErrorCodeKey` | エラーコードを出力する項目名 | `errorCode` |

`GetStatusCode(errorType)` で、対応表から HTTP ステータスコードを取得できます。
Razor Pages などで、自分で応答を組み立てる場合に使います。

## 関連する API

- @D3Fragments.AspNetCore.D3FragmentsServiceCollectionExtensions
- @D3Fragments.AspNetCore.ResultHttpExtensions
- @D3Fragments.AspNetCore.DomainProblemDetailsOptions
