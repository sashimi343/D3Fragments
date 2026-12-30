# Razor Pages

In Razor Pages and MVC views, errors are displayed together with the input form instead of being returned as Problem Details responses.
With `AddDomainErrors`, you can add domain errors to `ModelState`.

A `DomainException` that you do not catch in Razor Pages is not converted into a Problem Details response and is left to the standard ASP.NET Core exception handling (see [Error responses](01-error-responses.md#endpoints-subject-to-conversion)).

## Adding errors to ModelState

`ModelState.AddDomainErrors(errors)` adds each error to `ModelState`.

- An error with an `Error.Target` is added with the `Target` as its key. If the key matches the name of an input field, the error is displayed for that field.
- An error without a `Target` is added as a model-level error (with an empty key).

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

If you catch the `DomainException` instead of using `TryExecuteAsync`, pass `exception.Errors`.

```csharp
catch (DomainException exception)
{
    ModelState.AddDomainErrors(exception.Errors);
    Response.StatusCode = options.Value.GetStatusCode(exception.ErrorType);
    return Page();
}
```

In this example, the HTTP status code for the kind of error is obtained from `IOptions<DomainProblemDetailsOptions>` and set on the response.

## Associating errors with input fields

To display an error for a specific input field, specify `target` when you create the error.

```csharp
throw new DomainException(Error.Conflict("This email address is already registered.", target: "Input.EmailAddress"));
```

For validators, specify it with the `target` constructor parameter (see [Input validation](../03-domain/05-validation.md)).

## Keeping the Version on an edit page

To detect updates made by other users while an edit page is open, keep the `Version` of the displayed aggregate in a hidden field and pass it to the Command when saving.
For how to check it in the Handler, see [Detecting updates made while an edit page is open](../05-efcore/01-dbcontext.md#detecting-updates-made-while-an-edit-page-is-open).

```cshtml
<form method="post">
    <div asp-validation-summary="All"></div>
    <input type="hidden" asp-for="Version" />
    <input asp-for="Title" />
    <button>Save</button>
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
> When you redisplay the page with the user's input after a conflict, do not replace `Version` with the latest value.
> If you do, the next save does not detect the conflict and overwrites the other user's changes.
> To edit from the latest content, the user needs to open the page again.

## Related APIs

- @D3Fragments.AspNetCore.ModelStateDictionaryExtensions
- @D3Fragments.Application.RequestExecutorExtensions
