# Authentication and account provisioning

ZiApp uses ASP.NET Core Identity backed by PostgreSQL. Identity credentials are
stored in dedicated `auth_*` tables and linked one-to-one with the domain
`user_accounts` table.

## Account policy

- There is no public registration endpoint.
- Only a user in the `SuperAdmin` role can call `POST /api/admin/accounts`.
- An operator with access to the server can also run the `create-user` command.
  This is how the first administrator is created.
- An administrator can create either a regular user or another
  administrator.
- Email addresses are unique, across both roles.
- New accounts are active immediately. No email is sent, so there is no email
  confirmation or "forgot password" link. An administrator can
  [set a new password](#manage-other-accounts).
- Five failed login attempts lock an account for 15 minutes.
- Passwords require at least 12 characters, uppercase and lowercase letters, a
  digit, and a non-alphanumeric character.

## What each role can do

| Feature | `User` | `SuperAdmin` |
| --- | --- | --- |
| Own portfolios, trades, exchange rates, holdings, performance, cash and tax reports | Yes | No, `403` |
| Read the stock/ETF catalog and splits | Yes | Yes |
| Add stocks and ETFs, record and correct splits | No, `403` | Yes |
| Change own name, email, password and [personal settings](#personal-settings) | Yes | Yes |
| Create, list and manage other accounts | No, `403` | Yes, without their portfolios |

An administrator who also invests needs two accounts, each with its own email
address.

## Change your own account

Both roles use the same endpoints. `GET /api/auth/me` reads the account.

| Request | Body | Needs the current password |
| --- | --- | --- |
| `PUT /api/account` | `displayName`, `email`, `preferredLanguage`, `currentPassword` | Only when `email` changes |
| `POST /api/account/password` | `currentPassword`, `newPassword` | Yes |
| `PUT /api/account/personalization` | `mode`, `theme`, `hue` | No |

After an email or password change this browser stays signed in and every other session
of the account ends. Wrong current passwords count towards the same lockout as failed
sign-ins: the fifth one locks the account for 15 minutes.

`preferredLanguage` is the language of the app after a sign-in. Without it the saved language stays. A new language ends no session.

### Personal settings

`GET /api/auth/me`, the login and all requests above return the settings in `personalization`:

| Setting | Values | Without it |
| --- | --- | --- |
| `mode` | `Light` or `Dark` | Light or dark like the device |
| `theme` | 1 to 32 small Latin letters, such as `blue` | The first theme of the web app |
| `hue` | 0 to 359, the person's own color on the color wheel | No own color yet |

- The request replaces all settings, so send every one that should stay.
- The web app owns the [list of themes](https://github.com/povverster/zi-app-web/blob/main/docs/themes-ui.md) and their colors. A new theme
  needs no change here.
- Administrators do not see the settings of other accounts.
- All settings are one JSON document in `user_accounts.personalization`. The column is empty until the first change. A new setting needs a
  property in `Personalization` and no migration. Migration `20270101225510_AddPersonalization` adds the column and changes no account.

## API version

`GET /api/admin/version` returns the [version of the API](../ci-cd.md#version), for example `{"version":"1.2.3"}`. Only an administrator can read it.

## Manage other accounts

Only an administrator can use these endpoints. They return the ID, email, name,
role, language, status and creation date, and never anything about portfolios.

| Request | Effect |
| --- | --- |
| `GET /api/admin/accounts?page=1&pageSize=20` | Lists everyone except yourself, oldest first |
| `GET /api/admin/accounts/{id}` | Reads one account |
| `PUT /api/admin/accounts/{id}` | Saves `displayName`, `email`, `role` and `preferredLanguage`. A new email or role ends the person's sessions |
| `POST /api/admin/accounts/{id}/password` | Sets `newPassword`, removes a lockout and ends the person's sessions |
| `POST /api/admin/accounts/{id}/disable` | Ends the person's sessions and blocks sign-in |
| `POST /api/admin/accounts/{id}/enable` | Allows sign-in again with the existing password |
| `POST /api/admin/accounts/{id}/delete` | Permanently deletes the account and its records. Needs `confirmName`. Returns `204` |

- Disabling keeps the portfolios and trades in the database, and the email address
  stays occupied.
- Deleting removes the account together with its portfolios, trades, cash and balance records and
  tax settings, in one transaction. It cannot be undone; only a database backup made earlier
  still has the records. The email address becomes free.
- `confirmName` must be the account's current name, with the same upper and lower case. Extra
  spaces do not matter.
- Stocks, exchange rates and splits are shared by everyone, so deleting an account keeps them.
  Splits that person recorded stay without the recorder's ID.
- Making a user an administrator keeps their portfolios, but nobody can open them
  until the account is a regular user again.
- You cannot manage your own account here (`409 OwnAccount`). Changes run one at a time and
  check again that you are an active administrator. Two administrators therefore cannot
  remove each other at the same moment, and at least one always remains.

## Error codes

| Status and `code` | Meaning |
| --- | --- |
| `409 EmailTaken` | Another account uses this email address |
| `409 OwnAccount` | Use `/api/account` for your own account |
| `400 WrongPassword` | The current password is wrong. The session stays valid |
| `400 InvalidPassword` | The new password does not follow the password policy |
| `400 NameMismatch` | The typed name is not the account's name. Nothing was deleted |
| `400 InvalidDetails` | The name, email address or role is invalid |
| `429 TooManyAttempts` | The account is locked after wrong passwords |

Email addresses are compared without surrounding spaces and without regard to upper and
lower case. Unique indexes on `user_accounts.normalized_email` and
`auth_users.normalized_user_name` enforce this in the database too.

The API log records account changes with account IDs only.

## Create a user from the command line

Use this for the first administrator, or whenever you prefer the terminal to
the **Create account** page. Check which database the API points to and apply the
migrations first. From `zi-app-api` run:

```powershell
dotnet run --project src/ZiApp.Api -- create-user admin@example.com "Main Administrator" --admin
```

The command asks for the password twice without showing it. Never put a password in
the arguments, `appsettings.json`, source control or logs. The API can keep running.

| Part | Meaning |
| --- | --- |
| `admin@example.com` | The email address used to sign in |
| `"Main Administrator"` | The display name, in quotation marks if it has spaces |
| `--admin` | Creates an administrator. Without it the account is a regular user |
| `--language Ukrainian` | `English` (default), `Ukrainian` or `Russian` |

| Message | Meaning |
| --- | --- |
| `Created …. They can sign in now.` | The account is ready |
| `Nothing changed. An account with this email already exists.` | The existing account, role and password stay as they were |
| `Nothing changed. Passwords must …` | Choose a password that follows the policy above |
| `The user was not created. …` | The passwords differ or the database is unavailable |

The exit code is `0` on success, `1` if the account was not created and `2` for wrong
arguments. A script can send the password as one line of standard input.

On the staging VM use the [server script](https://github.com/povverster/zi-app-deploy/blob/main/docs/03-operations.md#create-a-user).

## Browser authentication flow

The React application now uses this flow through its same-origin development
proxy. Production still needs a same-origin TLS reverse proxy. Authentication
uses an HTTP-only cookie instead of exposing a session token to JavaScript.

1. Call `GET /api/auth/csrf` and read `token` from the JSON response.
2. Send the token in the `X-CSRF-TOKEN` header when calling
   `POST /api/auth/login`.
3. Allow the browser to store and send the `ziapp.auth` cookie.
4. Call `GET /api/auth/me` to restore the signed-in account after a page reload.
5. Fetch a fresh CSRF token after login and use it for state-changing requests,
   including account creation and logout.
6. Call `POST /api/auth/logout` with the CSRF header to end the session.

Example login body:

```json
{
  "email": "admin@example.com",
  "password": "replace-with-a-strong-password"
}
```

Example account-creation body:

```json
{
  "email": "investor@example.com",
  "displayName": "Investor",
  "password": "replace-with-a-strong-password",
  "role": "User",
  "preferredLanguage": "Ukrainian"
}
```

Supported role values are `User` and `SuperAdmin`. Supported language values are
`English`, `Ukrainian`, and `Russian`.

### Implemented browser client, 2026-10-16

The [web authentication handoff](../../../zi-app-web/docs/authentication-ui.md)
records localized login/restoration/logout, route guards and administrator creation.
The client fetches fresh CSRF tokens for each write, never automatically retries
mutations, and preserves a session display if logout cannot be confirmed.
Protected 401 responses expire private UI; 403 remains a permission error.
The API still enforces authorization independently.

From the web repository, `npm run test:auth:real` builds this API and starts it
on temporary port 5511 with a generated, labelled disposable PostgreSQL database.
It migrates/seeds only that fixture and removes it after tests. Five real browser
cases passed for cookie/CSRF behavior, login failures, role enforcement, provisioning,
reload, language mapping and logout/expiry, including multiple tabs.
No personal DB, API runtime code or migration changed in this UI stage.
Account management and own-account changes were added on 2026-12-31. Password recovery
by email and email invitations remain unimplemented.

## Cookie and CSRF defaults

- The authentication and antiforgery cookies are HTTP-only and `SameSite=Strict`.
- Production cookies require HTTPS.
- The authentication session lasts eight hours and uses sliding expiration.
- Every request checks the session against the database. A password, email or role change,
  or disabling or deleting the account, takes effect at once. Health checks skip this check.
- API authorization failures return status `401` or `403`, not HTML redirects.
- Login, logout and every account change validate the antiforgery header.

Before running multiple production API replicas, the infrastructure stage must
persist and share ASP.NET Core Data Protection keys. Until that is configured, an
API restart can invalidate existing login cookies.
