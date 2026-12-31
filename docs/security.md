# Accounts and sign-in

Bindex has its own accounts for the people who use it. These are separate from the users Bindex finds in customer data.

## First run

The first time anyone opens the web app, it asks for the first administrator: a user name, a display name and a password of at least 12 characters. Once one account exists, this setup step is closed for good.

For automated installs, set `BINDEX_ADMIN_USER` and `BINDEX_ADMIN_PASSWORD` in `.env` (or `Bindex__Auth__BootstrapAdminUserName` and `Bindex__Auth__BootstrapAdminPassword`). The API creates that administrator at start-up if no account exists yet. Remove the values once the account exists.

## Roles

| Role | Can do |
| --- | --- |
| **Admin** | Everything, including managing accounts |
| **Mapper** | Read everything; manage sources, mappings, syncs and the review queue |
| **Auditor** | Read everything; export the audit log and its verification reports |
| **Viewer** | Read only |

The API is safe by default: every endpoint under `/api` needs a signed-in user, apart from health, info and sign-in itself, and every endpoint that changes data (anything other than GET) also needs Mapper or Admin. Audit export and reports need Auditor or Admin; accounts need Admin.

## Sessions

- Sign-in sets an `HttpOnly`, `SameSite=Strict` cookie named `bindex.session`. It lasts 8 hours and is extended while in use (`Bindex:Auth:SessionHours`).
- The keys that sign session cookies are stored in PostgreSQL (`data_protection_keys`), so sessions survive restarts and work across several API instances.
- Changing an account's password, role or status signs it out everywhere on its next request.
- Put Bindex behind HTTPS in production. The cookie is then marked `Secure` automatically.

## Passwords and lockout

- Passwords are hashed with PBKDF2 (ASP.NET Core's password hasher), at least 12 characters.
- After 5 failed sign-ins in a row the account locks for 15 minutes (`Bindex:Auth:MaxFailedSignIns`, `Bindex:Auth:LockoutMinutes`). An administrator's password reset unlocks it.
- Every failed sign-in gets the same message, whether the account is unknown, locked, disabled or the password is wrong, so the response never reveals which accounts exist.
- The last active administrator cannot be demoted or disabled.

## Turning sign-in off (development only)

`Bindex:Auth:Mode=Disabled` makes every request act as an administrator. It exists for local development and automated tests, and the API logs a warning at start-up when it is set. Never use it on a server other people can reach.

## Hardening

| Protection | Where | Setting |
| --- | --- | --- |
| `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer` | every API and web response | none |
| `Content-Security-Policy: default-src 'none'` and `Cache-Control: no-store` | every `/api` response | none |
| Content Security Policy that allows only the app's own scripts | web app (nginx) | `web/nginx.conf` |
| Sign-in and setup rate limit, per client address (HTTP 429 when exceeded) | `/api/auth/login`, `/api/auth/setup` | `Bindex:Security:SignInAttemptsPerMinute` (default 20) |
| Request body size limit | API and nginx | `Bindex:Security:MaxRequestBodyBytes` (default 5 MB) |
| `X-Bindex-Client` header required on every change | all non-GET `/api` endpoints when sign-in is on | none |

The client header works alongside the `SameSite=Strict` cookie. A page on another site can make a browser send a form or a simple request, but it cannot add a custom header without the API's permission, and the API grants none. Scripts and tools that call the API must send `X-Bindex-Client: <anything>` on POST, PUT, PATCH and DELETE.

Behind a reverse proxy, forward the client address (`X-Forwarded-For`) and enable forwarded headers, so the rate limit counts real clients rather than the proxy.

Dependabot (`.github/dependabot.yml`) opens weekly update pull requests for NuGet, npm, GitHub Actions and the Docker base images, and CI checks each one. CI also fails a build when a NuGet package (direct or transitive) has a known vulnerability, or when a production npm package has one rated high or critical.

## Single sign-on (OpenID Connect)

Bindex can sign people in through your identity provider (Microsoft Entra ID, Keycloak, Okta and other OpenID Connect providers), alongside its own local accounts. It uses the authorization code flow with PKCE. No tokens are stored: after sign-in, Bindex keeps only its own session cookie, with the person's name and their Bindex role. It is off by default.

Roles come from one claim in the ID token (`roles` for app roles, or `groups`). Each claim value maps to a Bindex role, and the highest one wins. People with no mapped value get `DefaultRole`, or are refused when that is empty. Signing out ends the Bindex session but not the session at the provider.

Bindex refuses to start if single sign-on is enabled with unusable settings, and says which setting is wrong.

### Microsoft Entra ID

1. In the Entra admin centre, register an application. Add the redirect URI `https://bindex.example.com/api/auth/oidc/callback` (type **Web**) and create a client secret.
2. Under **App roles**, add roles such as `Bindex.Admins`, `Bindex.Mappers`, `Bindex.Auditors`, `Bindex.Viewers`, and assign them to users or groups in **Enterprise applications**.
3. Configure Bindex (environment variables shown; the secret must never go in a file):

```bash
Bindex__Auth__Oidc__Enabled=true
Bindex__Auth__Oidc__Authority=https://login.microsoftonline.com/<tenant-id>/v2.0
Bindex__Auth__Oidc__ClientId=<application-client-id>
Bindex__Auth__Oidc__ClientSecret=<client-secret>
Bindex__Auth__Oidc__ButtonText=Sign in with Microsoft
Bindex__Auth__Oidc__RoleClaim=roles
Bindex__Auth__Oidc__RoleMappings__Bindex.Admins=Admin
Bindex__Auth__Oidc__RoleMappings__Bindex.Mappers=Mapper
Bindex__Auth__Oidc__RoleMappings__Bindex.Auditors=Auditor
Bindex__Auth__Oidc__RoleMappings__Bindex.Viewers=Viewer
```

### Keycloak

1. Create a client (OpenID Connect, client authentication on), with the valid redirect URI `https://bindex.example.com/api/auth/oidc/callback`.
2. Add a **Group Membership** mapper to the client's dedicated scope, with token claim name `groups` and "Full group path" off.
3. Configure Bindex:

```bash
Bindex__Auth__Oidc__Enabled=true
Bindex__Auth__Oidc__Authority=https://keycloak.example.com/realms/<realm>
Bindex__Auth__Oidc__ClientId=bindex
Bindex__Auth__Oidc__ClientSecret=<client-secret>
Bindex__Auth__Oidc__RoleClaim=groups
Bindex__Auth__Oidc__RoleMappings__bindex-admins=Admin
Bindex__Auth__Oidc__RoleMappings__bindex-mappers=Mapper
Bindex__Auth__Oidc__DefaultRole=Viewer
```

| Setting | Default | Meaning |
| --- | --- | --- |
| `Enabled` | `false` | Turns single sign-on on |
| `Authority` | | The provider's issuer URL (https) |
| `ClientId`, `ClientSecret` | | From the provider's app registration |
| `ButtonText` | Sign in with your organisation | Label on the sign-in page |
| `Scopes` | `openid`, `profile`, `email` | Scopes requested |
| `RoleClaim` | `roles` | Claim whose values decide the role |
| `RoleMappings` | | Claim value → Admin, Mapper, Auditor or Viewer |
| `DefaultRole` | none | Role for people with no mapped value; empty refuses them |
| `CallbackPath` | `/api/auth/oidc/callback` | Redirect URI path registered at the provider |
| `RequireHttpsMetadata` | `true` | Set to `false` only for a local test provider |
