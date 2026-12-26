using System.Reflection;

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging;

namespace D3Fragments.AspNetCore;

// APIで発生したDomainException以外は処理せず、後続のハンドラ（最終的にはエラーページや500応答などの標準の例外処理）に任せる
internal sealed partial class DomainExceptionHandler(ILogger<DomainExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not DomainException domainException || !IsApi(httpContext))
        {
            return false;
        }

        LogDomainException(logger, domainException, domainException.ErrorType);
        await new DomainProblemResult(domainException.Errors, domainException.ErrorCode).ExecuteAsync(httpContext);
        return true;
    }

    private static bool IsApi(HttpContext httpContext)
    {
        // 例外処理ミドルウェアがHttpContextのエンドポイントを消去するため、発生元はIExceptionHandlerFeatureから取得する
        var metadata = httpContext.Features.Get<IExceptionHandlerFeature>()?.Endpoint?.Metadata;
        if (metadata?.GetMetadata<ControllerActionDescriptor>() is not { } action)
        {
            // Minimal APIのエンドポイントは、ハンドラのMethodInfoをメタデータに持つ（Razor PagesとBlazorは持たない）
            return metadata?.GetMetadata<MethodInfo>() is not null;
        }

        // [ApiController]はアセンブリにも付けられるが、その場合はエンドポイントのメタデータに含まれない
        return metadata.GetMetadata<IApiBehaviorMetadata>() is not null
            || action.ControllerTypeInfo.Assembly.GetCustomAttributes().OfType<IApiBehaviorMetadata>().Any()
            || !AcceptsHtml(httpContext.Request);
    }

    // [ApiController]のないコントローラは画面用かAPI用か区別できないため、ブラウザの画面遷移（text/htmlを明示する）かどうかで判断する
    private static bool AcceptsHtml(HttpRequest request) =>
        request.GetTypedHeaders().Accept.Any(x => x.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase));

    [LoggerMessage(Level = LogLevel.Information, Message = "A domain exception occurred. ErrorType: {ErrorType}")]
    private static partial void LogDomainException(ILogger logger, Exception exception, ErrorType errorType);
}
