# Notes

## Write with UserManager only inside a Command

The stores registered by `AddD3FragmentsStores` do not save changes by themselves.
If you call a `UserManager<TUser>` write method (`CreateAsync`, `SetTwoFactorEnabledAsync`, `AddOrUpdatePasskeyAsync`, and so on) outside a Command, the changes are lost without any error.
Perform writes inside a Command (in the infrastructure layer implementation of an interface defined by the application).

In the presentation layer, use `UserManager<TUser>` only for reading (getting the signed-in user, showing the two-factor authentication settings, and so on).

`UserManager<TUser>` writes are not saved in after-commit domain event handlers either, because changes made by after-commit handlers are discarded (see [Domain event handlers](../04-application/03-domain-event-handlers.md)).
To change a user after the commit, execute another Command from the handler.

## Security stamps and re-issuing cookies

Identity changes the user's security stamp on security-related operations such as changing the password.
The application cookie is validated against the security stamp periodically (every 30 minutes by default), so once the stamp changes, the user's sessions are signed out at the next validation.

When a signed-in user performs an operation that changes their own stamp, the session that performed the operation is also signed out unless you do something.
To keep the session, re-issue the cookie with `RefreshSignInAsync` after the Command succeeds.

```csharp
public async Task<IActionResult> OnPostEnableEmailAsync()
{
    UserAccount account = await GetCurrentAccountAsync();
    IReadOnlyList<string> codes = await enableEmail.ExecuteAsync(new EnableEmailTwoFactorCommand(account.Id), HttpContext.RequestAborted);
    // Enabling two-factor authentication changes the security stamp, so re-issue our own cookie
    await SignInManager.RefreshSignInAsync(account);
    return ShowRecoveryCodes(codes, "Two-factor authentication has been enabled.");
}
```

Whether each `UserManager<TUser>` method changes the security stamp is as follows (for .NET 10 and .NET 11).

| Security stamp | Methods |
|---|---|
| Changed | `SetTwoFactorEnabledAsync` (both enabling and disabling), `ResetAuthenticatorKeyAsync`, password-related methods such as `ChangePasswordAsync`, `SetUserNameAsync`, `SetEmailAsync`, `ChangeEmailAsync`, `SetPhoneNumberAsync`, `ChangePhoneNumberAsync`, `RemoveLoginAsync`, `UpdateSecurityStampAsync` |
| Not changed | Generating and redeeming recovery codes, adding, updating, and removing passkeys, adding and removing roles, adding claims, lockout-related methods, saving the authentication tokens of external identity providers |

Which operations keep the session and which ones sign out other sessions is up to the application.

> [!NOTE]
> Removing a passkey does not change the security stamp, so other sessions signed in with that passkey are not signed out.
> To also sign out other sessions when removing a leaked passkey, call `UpdateSecurityStampAsync` in the same Command.

## Locking an account

When an administrator locks an account, call `UpdateSecurityStampAsync` in the same Command as `SetLockoutEndDateAsync`.

```csharp
public async Task LockAsync(UuidV7 accountId)
{
    UserAccount account = await GetAsync(accountId);
    (await users.SetLockoutEndDateAsync(account, DateTimeOffset.MaxValue)).ToResult().ThrowIfFailure();
    (await users.UpdateSecurityStampAsync(account)).ToResult().ThrowIfFailure();
}
```

These operations can fail in the user validation that runs after the value is changed.
If you return the failure as a `Result`, only the lockout end date may be saved without changing the security stamp, so throw an exception with `ThrowIfFailure` to discard the changes.

Lockout only rejects new sign-ins; it does not invalidate cookies that have already been issued.
If you also change the security stamp, signed-in sessions end at the next validation.
If the account is locked after `Verify*` succeeds and before the cookie is issued, the issued cookie also becomes invalid at the next validation.

However, `VerifyRecoveryCodeAsync` does not check whether the user is locked out (see [Identity behavior](#identity-behavior)).
To also prevent a user who is locked in the middle of two-factor authentication from signing in with a recovery code, check `IsLockedOutAsync` first in the Command that verifies the recovery code.

> [!NOTE]
> Getting the user again just before issuing the cookie does not detect this lock.
> The Command and the presentation layer use the same `DbContext`, so the tracked user is returned as is.

## Overrides in SignInManager

`Verify*` do not use `SignInManager<TUser>`.
Overriding the following members in a class derived from `SignInManager<TUser>` does not change the results of `Verify*`, and causes no warning or exception.
To change the decisions, use the following instead.

| Member of `SignInManager<TUser>` | Alternative |
|---|---|
| `CanSignInAsync`, `PreSignInCheck` | For the confirmation state of the account, register an implementation of `IUserConfirmation<TUser>` (used when `SignIn.RequireConfirmedAccount` is `true`). For business conditions such as a deactivated member, decide in the Command |
| `IsTwoFactorEnabledAsync` | Override `GetTwoFactorEnabledAsync` in a class derived from `UserManager<TUser>`. Even if it returns `true`, two-factor authentication is not required when the user has no available two-factor method. To reject the sign-in in that case, check in the Command whether the result of `GetValidTwoFactorProvidersAsync` is empty |
| `IsLockedOut` | Override `IsLockedOutAsync` in a class derived from `UserManager<TUser>` |
| `ResetLockout` | Override `ResetAccessFailedCountAsync` in a class derived from `UserManager<TUser>` |

## Differences caused by leaving saving to the Unit of Work

Compared with `AddEntityFrameworkStores`, the following points differ.

- Duplicate user names: `UserManager<TUser>` checks for duplicates against saved users. Duplicates among users created in the same unit of saving cannot be detected; they cause a `DbUpdateException` from the database unique index on save. `DbUpdateException` is not a `DomainException`, so it is not converted into an error response.
- Concurrency conflicts: a conflict on the user's `ConcurrencyStamp` is reported by the Unit of Work as a `ConcurrencyConflictOccurredException`, not as an `IdentityResult` (`ConcurrencyFailure`). To retry on concurrent updates to the same account (such as the count of failed sign-in attempts), add `IRetryOnConflict` to the Command (see [Retrying on conflict](../04-application/02-pipeline-and-transactions.md#retrying-on-conflict)).

## Identity behavior

The following points are Identity behavior, not D3Fragments behavior.
If they do not fit your application's requirements, handle them in the application.

- Time: lockout checks and expiration, token expiration (such as email confirmation links), and authenticator app codes use the system clock, not `TimeProvider`. Replacing `TimeProvider` does not change these times.
- Expiration of the two-factor pending cookie: the two-factor pending cookie (`IdentityConstants.TwoFactorUserIdScheme`) expires in 5 minutes, and sliding expiration is enabled. Because of this, it can stay valid for more than 5 minutes while the user keeps entering codes.
- The two-factor pending cookie and security stamps: Identity in .NET 11 or later validates the security stamp when it reads the two-factor pending cookie. Because of this, if the security stamp changes before the code is entered (for example, by changing the password), two-factor authentication cannot be completed, and the user has to sign in again. Identity in .NET 10 does not validate it. `BeginTwoFactorSignInAsync` includes the security stamp in the cookie so that either version can read it.
- Recovery codes and lockout: like `TwoFactorRecoveryCodeSignInAsync`, `VerifyRecoveryCodeAsync` does not check whether the user can sign in or is locked out, and wrong codes do not count toward lockout. Check them in the Command if needed.
- Number of email codes sent: Identity does not limit how many times a two-factor code can be sent (see [Sign-in and sign-out](02-sign-in.md#sending-a-code-by-email)).
- Passkeys and two-factor authentication: signing in with a passkey does not require two-factor authentication (see [Sign-in and sign-out](02-sign-in.md#passkeys)).
