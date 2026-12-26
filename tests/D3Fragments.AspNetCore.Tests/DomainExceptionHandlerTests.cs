using System.Net;
using System.Reflection;
using System.Reflection.Emit;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace D3Fragments.AspNetCore.Tests;

public abstract class ApiControllerTestBase : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => throw new DomainException(ErrorType.Conflict, "conflict");
}

[ApiController]
public abstract class AttributedControllerBase : ApiControllerTestBase;

// 基底クラスの[ApiController]を継承する
[Microsoft.AspNetCore.Mvc.Route("api-controller")]
public sealed class AttributedController : AttributedControllerBase;

[Microsoft.AspNetCore.Mvc.Route("plain-controller")]
public sealed class PlainController : ApiControllerTestBase;

[Microsoft.AspNetCore.Components.Route("/component")]
public sealed class ThrowingComponent : ComponentBase
{
    protected override void OnInitialized() => throw new DomainException(ErrorType.Conflict, "conflict");
}

// 例外の発生元ごとの動作を、実際のミドルウェアとルーティングを通して確認する
public class DomainExceptionHandlerTests
{
    private const string Browser = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";

    private static DomainException Conflict() => new(ErrorType.Conflict, "conflict");

    private static async Task<HttpResponseMessage> GetAsync(string path, string? accept)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddD3FragmentsAspNetCore();
        builder.Services.AddControllers().AddApplicationPart(typeof(PlainController).Assembly);
        builder.Services.AddRazorPages();
        builder.Services.AddRazorComponents();

        await using var app = builder.Build();
        app.UseExceptionHandler("/error");
        app.Use((context, next) => context.Request.Path == "/middleware" ? throw Conflict() : next(context));
        app.UseRouting();
        app.Use((context, next) => context.Request.Query.ContainsKey("throw") ? throw Conflict() : next(context));
        app.UseAntiforgery();
        app.MapGet("/error", () => "error page");
        app.MapControllers();
        app.MapRazorPages();
        app.MapRazorComponents<ThrowingComponent>();
        app.MapGet("/minimal/success", () => "success");
        app.MapGet("/minimal/value", string () => throw Conflict());
        app.MapGet("/minimal/result", IResult () => throw Conflict());
        app.MapGet("/minimal/task", async Task<IResult> () =>
        {
            await Task.Yield();
            throw Conflict();
        });
        app.MapGroup("/group").MapGet("/minimal", IResult () => throw Conflict());
        app.MapGet("/request-delegate", (HttpContext _) => Task.FromException(Conflict()));
        await app.StartAsync(TestContext.Current.CancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (accept is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept", accept);
        }

        return await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("/api-controller", null)]
    [InlineData("/api-controller", Browser)]
    [InlineData("/minimal/value", null)]
    [InlineData("/minimal/value", Browser)]
    [InlineData("/minimal/result", Browser)]
    [InlineData("/minimal/task", Browser)]
    [InlineData("/group/minimal", Browser)]
    [InlineData("/minimal/success?throw", Browser)] // エンドポイントが決まった後のミドルウェア
    [InlineData("/plain-controller", null)]
    [InlineData("/plain-controller", "application/json")]
    [InlineData("/plain-controller", "*/*")]
    public async Task APIで発生したDomainExceptionはProblemDetailsに変換する(string path, string? accept)
    {
        using var response = await GetAsync(path, accept);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/plain-controller", Browser)]
    [InlineData("/plain-controller", "TEXT/HTML; charset=utf-8")]
    [InlineData("/page", null)]
    [InlineData("/page", "application/json")]
    [InlineData("/page", Browser)]
    [InlineData("/component", null)]
    [InlineData("/component", Browser)]
    [InlineData("/request-delegate", null)]
    [InlineData("/middleware", null)] // エンドポイントが決まる前のミドルウェア
    public async Task API以外で発生したDomainExceptionは標準の例外処理に任せる(string path, string? accept)
    {
        using var response = await GetAsync(path, accept);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("error page", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task アセンブリにApiControllerがあるコントローラはHTMLを要求されても変換する()
    {
        // テストのアセンブリに付けると属性のないコントローラを確認できなくなるため、動的アセンブリを使う
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("ApiControllerAssembly"),
            AssemblyBuilderAccess.Run,
            [new CustomAttributeBuilder(typeof(ApiControllerAttribute).GetConstructor([])!, [])]);
        var controller = assembly.DefineDynamicModule("Main").DefineType("DynamicController", TypeAttributes.Public).CreateType();
        await using var services = new ServiceCollection().AddLogging().AddD3FragmentsAspNetCore().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services, Request = { Headers = { Accept = Browser } } };
        context.Features.Set<IExceptionHandlerFeature>(new ExceptionHandlerFeature
        {
            Endpoint = new Endpoint(
                null,
                new EndpointMetadataCollection(new ControllerActionDescriptor { ControllerTypeInfo = controller.GetTypeInfo() }),
                null),
        });

        var handled = await services.GetRequiredService<IExceptionHandler>().TryHandleAsync(context, Conflict(), CancellationToken.None);

        Assert.True(handled);
    }
}
