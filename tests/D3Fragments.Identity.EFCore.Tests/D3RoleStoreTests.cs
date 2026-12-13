using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace D3Fragments.Identity.EFCore.Tests;

public sealed class D3RoleStoreTests : IDisposable
{
    private readonly IdentityTestHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task ロールの作成と更新を1回の保存で行える()
    {
        await _host.InScopeAsync(async provider =>
        {
            var role = new AccountRole("Admin");
            Assert.True((await provider.Roles().CreateAsync(role)).Succeeded);
            Assert.True((await provider.Roles().SetRoleNameAsync(role, "Administrators")).Succeeded);
            Assert.True((await provider.Roles().UpdateAsync(role)).Succeeded);

            Assert.False(await _host.InScopeAsync(other => other.Roles().RoleExistsAsync("Admin")));
            Assert.False(await _host.InScopeAsync(other => other.Roles().RoleExistsAsync("Administrators")));
            await provider.SaveAsync();
        });

        Assert.True(await _host.InScopeAsync(provider => provider.Roles().RoleExistsAsync("Administrators")));
    }

    [Fact]
    public async Task 追跡されていないロールも更新できる()
    {
        await _host.InScopeAsync(async provider =>
        {
            await provider.Roles().CreateAsync(new AccountRole("Admin"));
            await provider.SaveAsync();
        });
        var detached = await _host.InScopeAsync(provider =>
            provider.GetRequiredService<AppIdentityDbContext>().Roles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));

        await _host.InScopeAsync(async provider =>
        {
            detached.Name = "Administrators";
            detached.NormalizedName = "ADMINISTRATORS";
            Assert.True((await provider.Roles().UpdateAsync(detached)).Succeeded);
            await provider.SaveAsync();
        });

        Assert.True(await _host.InScopeAsync(provider => provider.Roles().RoleExistsAsync("Administrators")));
    }

    [Fact]
    public async Task UpdateAsync_引数と状態を検証する()
    {
        await _host.InScopeAsync(async provider =>
        {
            var store = provider.GetRequiredService<IRoleStore<AccountRole>>();
            var role = new AccountRole("Admin");
            provider.GetRequiredService<AppIdentityDbContext>().Add(role);

            var exception = await Assert.ThrowsAsync<ArgumentNullException>(() => store.UpdateAsync(null!, TestContext.Current.CancellationToken));
            Assert.Equal("role", exception.ParamName);
            await Assert.ThrowsAsync<OperationCanceledException>(() => store.UpdateAsync(role, new CancellationToken(canceled: true)));
            store.Dispose();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => store.UpdateAsync(role, TestContext.Current.CancellationToken));
        });
    }
}
