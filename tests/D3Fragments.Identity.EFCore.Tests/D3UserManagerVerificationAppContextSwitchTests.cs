namespace D3Fragments.Identity.EFCore.Tests;

/// <summary>
/// AppContextのスイッチはプロセス全体に効くため、他のテストと並行して実行しない
/// </summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class AppContextSwitchCollection;

[Collection(typeof(AppContextSwitchCollection))]
public class D3UserManagerVerificationAppContextSwitchTests
{
    private const string Switch = "Microsoft.AspNetCore.Identity.CheckPasswordSignInAlwaysResetLockoutOnSuccess";

    private static async Task<(string Result, int AccessFailedCount)> RunAsync(bool original)
    {
        using var host = new SignInTestHost();
        await host.CreateUserAsync(configure: async (users, account) =>
        {
            await TwoFactorSetup.EnableAsync(users, account);
            await TwoFactorSetup.FailTwiceAsync(users, account);
        });
        var result = original
            ? await host.RunWithHttpContextAsync((_, signInManager, user) => signInManager.PasswordSignInAsync(user, SignInTestHost.Password, false, true))
            : await host.RunAsync((_, signInManager, user) => signInManager.UserManager.VerifyPasswordAsync(user, SignInTestHost.Password, true, false));
        return (result.ToString(), (await host.GetStateAsync()).AccessFailedCount);
    }

    [Fact]
    public async Task スイッチを明示的に無効にした場合は二要素認証が必要なら失敗回数をリセットしない()
    {
        AppContext.SetSwitch(Switch, false);

        var expected = await RunAsync(original: true);
        var actual = await RunAsync(original: false);

        Assert.Equal(expected, actual);
        Assert.Equal(2, actual.AccessFailedCount);
    }

    [Fact]
    public async Task スイッチが有効なら二要素認証が必要でも失敗回数をリセットする()
    {
#if NET11_0_OR_GREATER
        // Identity 11 以降はスイッチを最初の使用時に一度だけ読む（static readonly）ため、プロセス内で切り替えても標準の処理には反映されない。
        // 先に標準の処理を実行してスイッチが無効の状態で確定させ（他のテストに影響させないため）、期待値は直接与える
        await RunAsync(original: true);
#endif
        AppContext.SetSwitch(Switch, true);
        try
        {
#if NET11_0_OR_GREATER
            var expected = ("RequiresTwoFactor", 0);
#else
            var expected = await RunAsync(original: true);
#endif
            var actual = await RunAsync(original: false);

            Assert.Equal(expected, actual);
            Assert.Equal(0, actual.AccessFailedCount);
        }
        finally
        {
            AppContext.SetSwitch(Switch, false);
        }
    }
}
