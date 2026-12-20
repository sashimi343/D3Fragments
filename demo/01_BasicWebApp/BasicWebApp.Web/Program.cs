using System.Security.Claims;

using BasicWebApp.Application.Members;
using BasicWebApp.Domain.Members;
using BasicWebApp.Infrastructure.EFCore;
using BasicWebApp.Web;

using D3Fragments.Application;
using D3Fragments.AspNetCore;
using D3Fragments.EFCore;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorPages(options => options.Conventions.AuthorizePage("/Members/Index"));
builder.Services.AddControllers();
builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options =>
{
    var messages = options.ModelBindingMessageProvider;
    messages.SetAttemptedValueIsInvalidAccessor((_, field) => $"The value entered for {field} is invalid.");
    messages.SetValueIsInvalidAccessor(_ => "The value entered is invalid.");
    messages.SetValueMustNotBeNullAccessor(_ => "Enter a value.");
    messages.SetValueMustBeANumberAccessor(field => $"Enter a number for {field}.");
    messages.SetNonPropertyAttemptedValueIsInvalidAccessor(_ => "The value entered is invalid.");
});
builder.Services.AddScoped<PageErrorHandler>();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.TimeProvider = TimeProvider.System;
    options.Events.OnValidatePrincipal = async context =>
    {
        // Reject old cookies after the database is lost on restart
        string? email = context.Principal?.FindFirstValue(ClaimTypes.Email);
        string? id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (email is not null && id is not null)
        {
            var findMember = context.HttpContext.RequestServices.GetRequiredService<IRequestExecutor<FindMemberByEmailAddressQuery, Member?>>();
            Member? member = await findMember.ExecuteAsync(new FindMemberByEmailAddressQuery { EmailAddress = email }, context.HttpContext.RequestAborted);
            if (member?.Id.ToString() == id)
            {
                return;
            }
        }
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    };
});

// Outside Development, AddD3FragmentsApplication registers TimeProvider.System (it uses TryAdd, so the registration here takes precedence)
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<DemoTimeProvider>();
    builder.Services.AddSingleton<TimeProvider>(services => services.GetRequiredService<DemoTimeProvider>());
}

string connectionString = $"Data Source=BasicWebApp-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
builder.Services.AddSingleton(_ => new SqliteConnection(connectionString));

// Register D3Fragments-related classes
builder.Services.AddD3FragmentsApplication([typeof(BasicWebApp.Application.Books.GetBookQuery).Assembly]);
builder.Services.AddD3FragmentsEFCore<BasicWebAppDbContext>(
    [typeof(MemberType).Assembly, typeof(BookRepository).Assembly],
    config => config.UseSqlite(connectionString));
// Convert DomainException thrown by the API to ProblemDetails (pages handle it themselves)
builder.Services.AddD3FragmentsAspNetCore(options => options.HandleDomainException = true);

var app = builder.Build();

await app.Services.GetRequiredService<SqliteConnection>().OpenAsync();
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<BasicWebAppDbContext>().Database.EnsureCreatedAsync();
}

app.UseRequestLocalization("en-US");
app.UseExceptionHandler("/Error");

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();
app.UseWhen(context => context.Request.Path.StartsWithSegments("/api"), api => api.UseCsrfProtection());

app.MapStaticAssets();
app.MapControllers();
app.MapRazorPages()
   .WithStaticAssets();

app.Run();

public partial class Program;