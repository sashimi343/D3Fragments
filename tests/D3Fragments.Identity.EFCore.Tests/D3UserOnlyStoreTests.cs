using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace D3Fragments.Identity.EFCore.Tests;

public sealed class D3UserOnlyStoreTests : IDisposable
{
    private readonly IdentityTestHost _host = new(useRoles: false);

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task ユーザーの作成と更新を1回の保存で行い_保存するまでは書き込まない()
    {
        await _host.InScopeAsync(async provider =>
        {
            var account = new Account("taro");
            Assert.True((await provider.Users().CreateAsync(account, "Passw0rd!")).Succeeded);
            Assert.True((await provider.Users().UpdateSecurityStampAsync(account)).Succeeded);

            Assert.Null(await _host.InScopeAsync(other => other.Users().FindByNameAsync("taro")));
            await provider.SaveAsync();
        });

        Assert.NotNull(await _host.InScopeAsync(provider => provider.Users().FindByNameAsync("taro")));
    }

    [Fact]
    public async Task 追跡されていないユーザーも更新できる()
    {
        await _host.InScopeAsync(async provider =>
        {
            await provider.Users().CreateAsync(new Account("taro"));
            await provider.SaveAsync();
        });
        var detached = await _host.InScopeAsync(provider =>
            provider.GetRequiredService<AppUserOnlyDbContext>().Users.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));

        await _host.InScopeAsync(async provider =>
        {
            detached.PhoneNumber = "090-0000-0000";
            // UserManager.UpdateAsyncは検証で同じユーザーを別インスタンスとして読み込むため（Identityの制約）、ストアを直接呼ぶ
            Assert.True((await provider.GetRequiredService<IUserStore<Account>>().UpdateAsync(detached, TestContext.Current.CancellationToken)).Succeeded);
            await provider.SaveAsync();
        });

        Assert.Equal("090-0000-0000", (await _host.InScopeAsync(provider => provider.Users().FindByNameAsync("taro")))!.PhoneNumber);
    }

    [Fact]
    public async Task UpdateAsync_引数と状態を検証する()
    {
        await _host.InScopeAsync(async provider =>
        {
            var store = provider.GetRequiredService<IUserStore<Account>>();
            var account = new Account("taro");
            provider.GetRequiredService<AppUserOnlyDbContext>().Add(account);

            var exception = await Assert.ThrowsAsync<ArgumentNullException>(() => store.UpdateAsync(null!, TestContext.Current.CancellationToken));
            Assert.Equal("user", exception.ParamName);
            await Assert.ThrowsAsync<OperationCanceledException>(() => store.UpdateAsync(account, new CancellationToken(canceled: true)));
            store.Dispose();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => store.UpdateAsync(account, TestContext.Current.CancellationToken));
        });
    }
}
