# Security policy

## Reporting a vulnerability

Please report security issues privately, never in a public issue. Use GitHub's **Report a vulnerability** button on this repository's Security tab, which opens a private advisory.

Include what you found, how to reproduce it, and the version (`GET /api/info`). You will get an acknowledgement within 5 working days and a plan for a fix once the issue is confirmed.

## Supported versions

Bindex is in early development. Security fixes are made on `main` and included in the next release.

## How Bindex protects customer data

- **Self-hosted:** customer data never leaves the customer's network.
- **Read-only connectors:** Bindex only runs logged SELECT statements against sources, with timeouts and read-only sessions where the engine supports them.
- **Secrets stay out of the database:** source connection strings come from configuration (`Sources:<name>`), never from the API.
- **Accounts:** PBKDF2 password hashing, lockout, roles, and sessions in `HttpOnly`, `SameSite=Strict` cookies.
- **Defence in depth:** security headers, a sign-in rate limit, a request size limit, and a client header required on every change. See `docs/security.md`.
- **Tamper-evident audit log:** every change is hash-chained, and archives are verified before anything is deleted.
