# Razor Pages

Razor Pages や MVC のビューでは、エラーを Problem Details 応答で返すのではなく、入力フォームと一緒に表示します。
`AddDomainErrors` を使うと、ドメインのエラーを `ModelState` に追加できます。

Razor Pages で捕まえなかった `DomainException` は Problem Details 応答に変換されず、ASP.NET Core の標準の例外処理に任されます（[エラー応答](01-error-responses.md#変換の対象になるエンドポイント) を参照）。

## エラーを ModelState に追加する

`ModelState.AddDomainErrors(errors)` は、各エラーを `ModelState` に追加します。

- `Error.Target` があるエラーは `Target` をキーにして追加します。キーが入力項目の名前と一致すれば、その項目のエラーとして表示されます。
- `Target` がないエラーはモデル全体のエラー（空文字のキー）として追加します。

```csharp
public sealed class RegisterModel(IRequestExecutor<RegisterBookCommand, Book> registerBook) : PageModel
{
    [BindProperty]
    public BookInput Input { get; set; } = new();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        Result<Book> result = await registerBook.TryExecuteAsync(Input.ToCommand(), HttpContext.RequestAborted);
        if (result.IsFailure)
        {
            ModelState.AddDomainErrors(result.Errors);
            return Page();
        }

        return RedirectToPage("Index");
    }
}
```

`TryExecuteAsync` の代わりに `DomainException` を捕まえる場合は、`exception.Errors` を渡します。

```csharp
catch (DomainException exception)
{
    ModelState.AddDomainErrors(exception.Errors);
    Response.StatusCode = options.Value.GetStatusCode(exception.ErrorType);
    return Page();
}
```

この例では `IOptions<DomainProblemDetailsOptions>` から、エラーの種類に応じた HTTP ステータスコードを取得して設定しています。

## 入力項目とエラーを結びつける

エラーを特定の入力項目に表示したい場合は、エラーを作るときに `target` を指定します。

```csharp
throw new DomainException(Error.Conflict("このメールアドレスはすでに登録されています。", target: "Input.EmailAddress"));
```

バリデータの場合は、コンストラクタの `target` で指定します（[入力値の検証](../03-domain/05-validation.md) を参照）。

## 編集画面で Version を保持する

編集画面を開いている間に他の利用者が行った更新を検出するには、表示した集約の `Version` を hidden 項目で保持し、保存時に Command へ渡します。
Handler での確認方法は [編集画面を開いている間の更新を検出する](../05-efcore/01-dbcontext.md#編集画面を開いている間の更新を検出する) を参照してください。

```cshtml
<form method="post">
    <div asp-validation-summary="All"></div>
    <input type="hidden" asp-for="Version" />
    <input asp-for="Title" />
    <button>保存</button>
</form>
```

```csharp
public sealed record BookEditDto(string Title, long Version);

public sealed record GetBookForEditQuery(UuidV7 BookId) : IQuery<BookEditDto>;

public sealed class EditModel(
    IRequestExecutor<GetBookForEditQuery, BookEditDto> getBook,
    IRequestExecutor<ChangeBookTitleCommand, Unit> changeTitle) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public UuidV7 Id { get; set; }

    [BindProperty]
    public long Version { get; set; }

    [BindProperty]
    public string Title { get; set; } = "";

    public async Task OnGetAsync()
    {
        BookEditDto book = await getBook.ExecuteAsync(new GetBookForEditQuery(Id), HttpContext.RequestAborted);
        Version = book.Version;
        Title = book.Title;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        Result result = await changeTitle.TryExecuteAsync(
            new ChangeBookTitleCommand(Id, Version, Title), HttpContext.RequestAborted);
        if (result.IsFailure)
        {
            ModelState.AddDomainErrors(result.Errors);
            return Page();
        }

        return RedirectToPage("Index");
    }
}
```

> [!WARNING]
> 競合した後に入力内容を残して画面を再表示する場合は、`Version` を最新の値に置き換えないでください。
> 置き換えると、次の保存で競合が検出されず、他の利用者の変更を上書きします。
> 最新の内容から編集し直すには、利用者が画面を開き直す必要があります。

## 関連する API

- @D3Fragments.AspNetCore.ModelStateDictionaryExtensions
- @D3Fragments.Application.RequestExecutorExtensions
