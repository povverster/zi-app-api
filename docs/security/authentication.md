# Authentication and account provisioning

ZiApp uses ASP.NET Core Identity backed by PostgreSQL. Identity credentials are
stored in dedicated `auth_*` tables and linked one-to-one with the domain
`user_accounts` table.

## Account policy

- There is no public registration endpoint.
- Only a user in the `SuperAdmin` role can call `POST /api/admin/accounts`.
- An operator with access to the server can also run the `create-user` command.
  This is how the first super administrator is created.
- A super administrator can create either a regular user or another super
  administrator.
- Email addresses are unique, across both roles.
- New accounts are active immediately; email confirmation and password reset are
  not part of this stage.
- Five failed login attempts lock an account for 15 minutes.
- Passwords require at least 12 characters, uppercase and lowercase letters, a
  digit, and a non-alphanumeric character.

## What each role can do

| Feature | `User` | `SuperAdmin` |
| --- | --- | --- |
| Own portfolios, trades, exchange rates, holdings, performance, cash, tax and annual reports | Yes | No, `403` |
| Read the stock/ETF catalog and splits | Yes | Yes |
| Add stocks and ETFs, record and correct splits | No, `403` | Yes |
| Create accounts | No, `403` | Yes |

An administrator who also invests needs two accounts, each with its own email
address.

## Create a user from the command line

Use this for the first super administrator, or whenever you prefer the terminal to
the **Create account** page. Check which database the API points to and apply the
migrations first. From `zi-app-api` run:

```powershell
dotnet run --project src/ZiApp.Api -- create-user admin@example.com "Super Administrator" --admin
```

The command asks for the password twice without showing it. Never put a password in
the arguments, `appsettings.json`, source control or logs. The API can keep running.

| Part | Meaning |
| --- | --- |
| `admin@example.com` | The email address used to sign in |
| `"Super Administrator"` | The display name, in quotation marks if it has spaces |
| `--admin` | Creates a super administrator. Without it the account is a regular user |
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
records localized login/restoration/logout, route guards and super-admin creation.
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
Account listing/editing, password recovery/change and email invitations remain
unimplemented; do not infer those capabilities from the creation screen.

## Cookie and CSRF defaults

- The authentication and antiforgery cookies are HTTP-only and `SameSite=Strict`.
- Production cookies require HTTPS.
- The authentication session lasts eight hours and uses sliding expiration.
- API authorization failures return status `401` or `403`, not HTML redirects.
- Login, logout, and account creation validate the antiforgery header.

Before running multiple production API replicas, the infrastructure stage must
persist and share ASP.NET Core Data Protection keys. Until that is configured, an
API restart can invalidate existing login cookies.
