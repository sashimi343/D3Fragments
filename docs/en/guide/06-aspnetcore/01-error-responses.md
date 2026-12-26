# Error responses

D3Fragments converts domain errors into responses in the [Problem Details](https://www.rfc-editor.org/rfc/rfc9457) (RFC 9457) format.
It converts the following two:

- A `DomainException` thrown by a handler or other code
- A failed `Result` / `Result<T>`

## Converting DomainException

When you call `AddD3FragmentsAspNetCore` and enable `app.UseExceptionHandler()`, a `DomainException` thrown out of an API endpoint is converted into an error response.
A `DomainException` thrown in a web page, such as a Razor Page, is not converted (see [Endpoints subject to conversion](#endpoints-subject-to-conversion)).
Endpoints do not need to catch the exception.

```csharp
app.MapGet("/books/{id}", (UuidV7 id, IRequestExecutor<GetBookQuery, BookDto> executor, CancellationToken cancellationToken) =>
    executor.ExecuteAsync(new GetBookQuery(id), cancellationToken));
```

When the handler throws an `EntityNotFoundException`, the response looks like this:

```http
HTTP/1.1 404 Not Found
Content-Type: application/problem+json

{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.5",
  "title": "NotFound",
  "status": 404,
  "detail": "The specified Book is not found. (ID: 0193b2c4-7a1e-7c3d-9f2a-5b6c7d8e9f01)",
  "traceId": "00-..."
}
```

| Member | Contents |
|---|---|
| `status` | The HTTP status code for the `ErrorType` of the first error |
| `title` | The name of the `ErrorType` of the first error |
| `detail` | The messages of all errors, joined with line breaks |
| `errorCode` | The error code (`DomainException.ErrorCode`). Omitted if there is no error code |

The response is written through `IProblemDetailsService`, so you can also add members with `CustomizeProblemDetails` in `AddProblemDetails`.

## Endpoints subject to conversion

Whether a `DomainException` is converted depends on the kind of endpoint that threw it.
You do not need any additional settings, even in an application that has both APIs and web pages.

| Where the exception is thrown | Behavior |
|---|---|
| A controller with `[ApiController]` | Converted |
| A Minimal API defined with a lambda expression or a method | Converted |
| A controller without `[ApiController]` | Not converted if the `Accept` header of the request contains `text/html`; otherwise converted |
| Razor Pages, Blazor static SSR, middleware that runs before the endpoint is selected, and so on | Not converted |

An exception thrown in middleware that runs after routing has selected the endpoint is converted according to the kind of that endpoint.

Exceptions that are not converted are left to the standard ASP.NET Core exception handling.
If you specify a path, as in `app.UseExceptionHandler("/Error")`, the error page is displayed for a `DomainException` thrown in a web page.
The status code is then 500 regardless of the `ErrorType`.
If you do not specify a path, the response is a 500 response that does not contain the details of the error.
To display errors together with the input form, see [Razor Pages](02-razor-pages.md).

A controller without `[ApiController]` could serve either web pages or an API, and the two cannot be distinguished.
The decision is therefore based on whether the request contains `text/html`, which browsers send when they open a page.
We recommend adding `[ApiController]` to API controllers.
However, be careful when you add it to an existing controller, because it also changes other behavior. For example, attribute routing becomes mandatory, and invalid input automatically results in a 400 response.

> [!NOTE]
> Minimal APIs have the following exceptions:
>
> - An exception thrown in a handler that takes only `HttpContext` and returns `Task` (a `RequestDelegate`) is not converted.
> - An exception thrown in a handler that returns a web page with `RazorComponentResult` is converted in the same way as for an API.

> [!IMPORTANT]
> In v0.5 and earlier, every `DomainException` was converted regardless of where it was thrown.
> When you update to v0.6 or later, responses from the places marked "Not converted" in the table above change from error responses such as 404 and 409 to the result of the standard exception handling (500 by default).
> The log entry also changes, from Information written by D3Fragments to Error written by ASP.NET Core.

## Converting Result

In Minimal APIs, you can convert a `Result` into an `IResult` with `ToHttpResult`.

| Method | Response on success |
|---|---|
| `Result.ToHttpResult()` | 204 No Content |
| `Result<T>.ToHttpResult()` | 200 OK (with the value in the body) |
| `Result<T>.ToHttpResult(onSuccess)` | The response returned by `onSuccess` |

On failure, the error response has the same format as for `DomainException`.
`errorCode` contains the `Error.Code` of the first error.

```csharp
app.MapPost("/books", async (RegisterBookRequest body, IRequestExecutor<RegisterBookCommand, Book> executor, CancellationToken cancellationToken) =>
{
    Result<Book> result = await executor.TryExecuteAsync(body.ToCommand(), cancellationToken);
    return result.ToHttpResult(book => TypedResults.Created($"/books/{book.Id}", BookDto.From(book)));
});
```

## Changing status codes and error codes

Configure `DomainProblemDetailsOptions` with the delegate passed to `AddD3FragmentsAspNetCore`.

```csharp
builder.Services.AddD3FragmentsAspNetCore(options =>
{
    // Use 422 instead of 409 for InvalidState
    options.StatusCodeMap[ErrorType.InvalidState] = StatusCodes.Status422UnprocessableEntity;

    // Change the name of the member that holds the error code
    options.ErrorCodeKey = "code";
});
```

| Property | Description | Default |
|---|---|---|
| `StatusCodeMap` | A map from `ErrorType` to HTTP status codes. An `ErrorType` not in the map becomes 400 | See the table in [Result and errors](../03-domain/04-result-and-errors.md) |
| `ErrorCodeKey` | The name of the member that holds the error code | `errorCode` |

`GetStatusCode(errorType)` gets the HTTP status code from the map.
Use it when you build the response yourself, for example in Razor Pages.

## Related APIs

- @D3Fragments.AspNetCore.D3FragmentsServiceCollectionExtensions
- @D3Fragments.AspNetCore.ResultHttpExtensions
- @D3Fragments.AspNetCore.DomainProblemDetailsOptions
