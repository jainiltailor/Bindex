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
