# 注意点

## UserManager の書き込みは Command の中で行う

`AddD3FragmentsStores` のストアは、自身では変更を保存しません。
`UserManager<TUser>` の書き込みのメソッド（`CreateAsync`、`SetTwoFactorEnabledAsync`、`AddOrUpdatePasskeyAsync` など）を Command の外で呼び出すと、エラーにならずに変更が失われます。
書き込みは Command の中（アプリケーションが定義したインターフェースのインフラストラクチャ層の実装）で行ってください。

プレゼンテーション層では `UserManager<TUser>` を読み取り（ログイン中のユーザーの取得、二要素認証の設定の表示など）だけに使います。

Commit 後のドメインイベントハンドラでも、`UserManager<TUser>` の書き込みは保存されません。
Commit 後のハンドラによる変更は破棄されるためです（[ドメインイベントハンドラ](../04-application/03-domain-event-handlers.md) を参照）。
Commit 後にユーザーを変更したい場合は、ハンドラから別の Command を実行します。

## security stamp と Cookie の作り直し

Identity はパスワードの変更などのセキュリティに関わる操作で、ユーザーの security stamp を変えます。
アプリケーションの Cookie は定期的に（既定では30分ごとに）security stamp で検証されるため、stamp が変わると、次の検証でそのユーザーのセッションはログアウトされます。

ログイン中のユーザーが自分の stamp を変える操作をした場合、そのままでは操作したセッションもログアウトされます。
セッションを続ける場合は、Command が成功した後に `RefreshSignInAsync` で Cookie を作り直します。

```csharp
public async Task<IActionResult> OnPostEnableEmailAsync()
{
    UserAccount account = await GetCurrentAccountAsync();
    IReadOnlyList<string> codes = await enableEmail.ExecuteAsync(new EnableEmailTwoFactorCommand(account.Id), HttpContext.RequestAborted);
    // 二要素認証の有効化で security stamp が変わるため、自分の Cookie を作り直す
    await SignInManager.RefreshSignInAsync(account);
    return ShowRecoveryCodes(codes, "二要素認証を有効にしました。");
}
```

`UserManager<TUser>` のメソッドのうち、security stamp を変えるかどうかは次のとおりです（.NET 10・.NET 11 の場合）。

| security stamp | メソッド |
|---|---|
| 変える | `SetTwoFactorEnabledAsync`（有効化・無効化の両方）、`ResetAuthenticatorKeyAsync`、`ChangePasswordAsync` などのパスワード関連のメソッド、`SetUserNameAsync`、`SetEmailAsync`、`ChangeEmailAsync`、`SetPhoneNumberAsync`、`ChangePhoneNumberAsync`、`RemoveLoginAsync`、`UpdateSecurityStampAsync` |
| 変えない | 回復コードの作成と使用、パスキーの追加・更新・削除、ロールの追加・削除、クレームの追加、ロックアウト関連、外部 ID プロバイダーの認証トークンの保存 |

どの操作でセッションを続け、どの操作でほかのセッションを切るかは、アプリケーションが決めます。

> [!NOTE]
> パスキーを削除しても security stamp は変わらないため、そのパスキーでログインしたほかのセッションは切れません。
> 漏れたパスキーを削除するときにほかのセッションも切る場合は、同じ Command で `UpdateSecurityStampAsync` を呼び出してください。

## アカウントをロックする

管理者がアカウントをロックする場合は、`SetLockoutEndDateAsync` と同じ Command で `UpdateSecurityStampAsync` も呼び出します。

```csharp
public async Task LockAsync(UuidV7 accountId)
{
    UserAccount account = await GetAsync(accountId);
    (await users.SetLockoutEndDateAsync(account, DateTimeOffset.MaxValue)).ToResult().ThrowIfFailure();
    (await users.UpdateSecurityStampAsync(account)).ToResult().ThrowIfFailure();
}
```

これらの操作は、値を変更した後のユーザーの検証で失敗することがあります。
失敗を `Result` で返すと、security stamp を変えないままロックの期限だけが保存されることがあるため、`ThrowIfFailure` で例外にして変更を破棄してください。

ロックアウトは新しいサインインを拒否するだけで、発行済みの Cookie は無効になりません。
security stamp も変えると、次の検証でログイン中のセッションが切れます。
`Verify*` が成功してから Cookie を発行するまでの間にロックされた場合も、発行された Cookie は次の検証で無効になります。

ただし、`VerifyRecoveryCodeAsync` はロックアウト中かを確認しません（[Identity の仕様](#identity-の仕様) を参照）。
二要素認証の途中でロックされたユーザーが回復コードでログインすることも防ぐ場合は、回復コードを検証する Command で、先に `IsLockedOutAsync` を確認してください。

> [!NOTE]
> Cookie を発行する直前にユーザーを取り直しても、このロックは検出できません。
> Command とプレゼンテーション層が同じ `DbContext` を使い、追跡中のユーザーがそのまま返されるためです。

## SignInManager のオーバーライド

`Verify*` は `SignInManager<TUser>` を使いません。
`SignInManager<TUser>` の派生クラスで次のメンバーをオーバーライドしても、`Verify*` の結果は変わらず、警告や例外も発生しません。
判定を変える場合は、次の方法を使ってください。

| `SignInManager<TUser>` のメンバー | 代わりの方法 |
|---|---|
| `CanSignInAsync`、`PreSignInCheck` | アカウントの確認状態は、`IUserConfirmation<TUser>` の実装を登録する（`SignIn.RequireConfirmedAccount` を `true` にした場合に使われる）。会員の無効化などの業務上の条件は、Command で判定する |
| `IsTwoFactorEnabledAsync` | `UserManager<TUser>` の派生クラスで `GetTwoFactorEnabledAsync` をオーバーライドする。`true` を返しても、ユーザーが使える二要素認証の方法がなければ二要素認証は要求されない。その場合にサインインを拒否するには、Command で `GetValidTwoFactorProvidersAsync` の結果が空かを確認する |
| `IsLockedOut` | `UserManager<TUser>` の派生クラスで `IsLockedOutAsync` をオーバーライドする |
| `ResetLockout` | `UserManager<TUser>` の派生クラスで `ResetAccessFailedCountAsync` をオーバーライドする |

## 保存を Unit of Work に任せることによる違い

`AddEntityFrameworkStores` と比べて、次の点が異なります。

- ユーザー名の重複：`UserManager<TUser>` は保存済みのユーザーと比べて重複を確認します。同じ保存単位で作ったユーザー同士の重複は確認できず、保存時にデータベースの一意インデックスで `DbUpdateException` になります。`DbUpdateException` は `DomainException` ではないため、エラー応答には変換されません。
- 同時実行の競合：ユーザーの `ConcurrencyStamp` による競合は、`IdentityResult`（`ConcurrencyFailure`）ではなく、Unit of Work が `ConcurrencyConflictOccurredException` として報告します。同じアカウントへの同時の更新（ログインの失敗回数など）でやり直したい場合は、Command に `IRetryOnConflict` を追加します（[競合したらやり直す](../04-application/02-pipeline-and-transactions.md#競合したらやり直す)）。

## Identity の仕様

次の点は D3Fragments ではなく Identity の仕様です。
アプリケーションの要件に合わない場合は、アプリケーションで対応してください。

- 時刻：ロックアウトの判定と解除、トークン（メールの確認用リンクなど）の期限、認証アプリのコードは、`TimeProvider` ではなくシステムの時刻を使います。`TimeProvider` を替えても、これらの時刻は変わりません。
- 二要素認証待ちの Cookie の期限：二要素認証待ちの Cookie（`IdentityConstants.TwoFactorUserIdScheme`）の有効期限は5分で、有効期限の延長が有効です。そのため、コードの入力を続けていると、5分を超えて有効なままになることがあります。
- 二要素認証待ちの Cookie と security stamp：.NET 11 以降の Identity は、二要素認証待ちの Cookie を読み取るときに security stamp を検証します。そのため、コードを入力する前にパスワードの変更などで security stamp が変わると、二要素認証を完了できず、ログインからやり直すことになります。.NET 10 の Identity は検証しません。`BeginTwoFactorSignInAsync` は、どちらの版でも読み取れるように Cookie に security stamp を含めます。
- 回復コードとロックアウト：`VerifyRecoveryCodeAsync` は `TwoFactorRecoveryCodeSignInAsync` と同じく、サインインできるか・ロックアウト中かを確認せず、コードの誤りもロックアウトの回数に数えません。必要な場合は Command で確認してください。
- メールのコードの送信回数：Identity は二要素認証のコードを送る回数を制限しません（[ログインとログアウト](02-sign-in.md#メールでコードを送る) を参照）。
- パスキーと二要素認証：パスキーでのログインでは、二要素認証を求めません（[ログインとログアウト](02-sign-in.md#パスキー) を参照）。
