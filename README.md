# Bindex

[![CI](https://github.com/jainiltailor/Bindex/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/jainiltailor/Bindex/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10%20LTS-512BD4?logo=dotnet)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-17-4169E1?logo=postgresql&logoColor=white)
![React](https://img.shields.io/badge/React-TypeScript-61DAFB?logo=react&logoColor=black)
![Licence](https://img.shields.io/badge/licence-proprietary-lightgrey)

**See who has what, on which device, and why.**

Bindex is a self-hosted platform that connects to an organisation's existing databases, without changing them, and builds one trustworthy graph of **Users ↔ Devices ↔ Applications ↔ Permissions**, with a full audit trail of every change.

Most organisations already hold this data, but it sits in separate systems with different schemas and no binding tables between them. Bindex maps those sources onto a small canonical model, resolves identities across them, explains every relationship it infers, and records every change it sees.

> **Status:** v1.0.0. Working end to end on the demo estate: read-only connectors (SQL Server, PostgreSQL, CSV, REST, Microsoft Entra ID), a guided mapping wizard, identity resolution, activity and inferred links, a temporal store, scheduled syncs with a hash-chained audit log, policy findings with webhook and email alerts, reports, single sign-on, an accessible web app, backups and tested upgrades. Installs with Docker Compose or Helm.

![A person in Bindex: their devices, groups, access and timeline](docs/images/entity-view.png)

## Quick start

Requires [Docker Desktop](https://www.docker.com/products/docker-desktop/).

```bash
git clone https://github.com/jainiltailor/Bindex.git && cd Bindex
cp .env.example .env          # then set your own password
docker compose up --build -d
```

Open http://localhost:8080, create the first administrator, then press **Load demo: day 1**.

## Contents

- [How it works](#how-it-works)
- [Features at a glance](#features-at-a-glance)
- [Architecture](#architecture)
- [Repository layout](#repository-layout)
- [Run it](#run-it)
- [Connecting your own sources](#connecting-your-own-sources)
- [Develop](#develop)
- [Design principles](#design-principles)
- [Contributing, security and licence](#contributing-security-and-licence)

## How it works

1. **Connect:** read-only connectors for SQL Server, PostgreSQL, CSV and REST/JSON APIs.
2. **Map:** admins map source tables and columns to Users, Devices, Applications and Grants in a guided UI. Mappings are stored as versioned YAML.
3. **Resolve:** records from different systems are matched on strong keys (email, serial, MAC). Conflicts go to a review queue and are never merged silently.
4. **Link:** relationships come from explicit keys, same-row evidence or admin rules. Each one carries its derivation, a confidence score and the evidence behind it.
5. **Audit:** every sync is compared with the last one, and every change becomes an append-only, hash-chained audit event.
6. **Watch:** activity logs such as sign-ins become events, and repeated use infers `USES` links. Policy rules run after every sync and raise findings, such as leavers who still hold access or still sign in.

## Features at a glance

![The overview dashboard: counts, findings and recent changes](docs/images/home.png)

| Feature | What it answers | Docs |
| --- | --- | --- |
| Connectors | Read SQL Server, PostgreSQL, CSV, REST/JSON and Microsoft Entra ID sources read-only, with the exact queries documented | [connectors.md](docs/connectors.md) |
| Guided mapping | A wizard that suggests entity types, keys and columns from profiled data and previews the result | [mapping.md](docs/mapping.md) |
| Mapping files | Describe any schema in YAML, with a sandboxed expression language | [mapping.md](docs/mapping.md) |
| Identity and link resolution | Which records across systems are the same person or device | [resolution.md](docs/resolution.md) |
| Review and hidden links | What Bindex could not decide, and which columns look like undeclared references | [discovery.md](docs/discovery.md) |
| Provenance | Why a link exists: its derivation, confidence and source rows | [provenance.md](docs/provenance.md) |
| Effective access | What someone can do through nested groups, with the chain shown | [api.md](docs/api.md) |
| Activity and `USES` | Who actually uses a device, from sign-in logs | [mapping.md](docs/mapping.md) |
| Sync and audit log | What changed, when, and proof the history was not edited | [sync-and-audit.md](docs/sync-and-audit.md) |
| Policies and alerts | Leavers with access or still signing in, unassigned devices, unapproved models, with webhook and email alerts | [policies.md](docs/policies.md) |
| Reports and export | Access reviews and audit exports as CSV or JSON | [reports.md](docs/reports.md) |
| Accounts and roles | Admin, Mapper, Auditor and Viewer; local accounts or single sign-on (OIDC: Entra ID, Keycloak) | [security.md](docs/security.md) |
| Backups, upgrades and diagnostics | Backup and restore scripts, an upgrade path tested in CI, and a support bundle with secrets removed | [install.md](docs/install.md) |
| Install and scale | Docker Compose or Helm; measured sync throughput and graph queries at about 1M entities and 10M links | [install.md](docs/install.md), [performance.md](docs/performance.md) |
| Pitch kit | A five-minute demo script and likely questions | [pitch/demo-script.md](docs/pitch/demo-script.md), [pitch/faq.md](docs/pitch/faq.md) |

## Architecture

```mermaid
flowchart LR
    subgraph Customer systems
        SQL[(SQL Server)]
        PG[(PostgreSQL)]
        CSV[/CSV exports/]
        REST[REST / JSON APIs]
    end
    subgraph Bindex
        W[Worker: scheduled syncs] --> C[Read-only connectors]
        C --> M[Mapping engine]
        M --> R[Identity and link resolution]
        R --> A[Snapshot applier]
        A --> DB[(Bindex store: temporal graph, provenance, hash-chained audit)]
        DB --> P[Policy rules and alerts]
        API[API] --> DB
        WEB[Web app] --> API
    end
    SQL --> C
    PG --> C
    CSV --> C
    REST --> C
    P -->|webhook| CHAT[Teams / Slack]
    P -->|email| MAIL[SMTP]
```

## Repository layout

```text
src/
  Bindex.Api                        ASP.NET Core API (REST + OpenAPI)
  Bindex.Worker                     runs due syncs on a schedule
  Bindex.Pipeline                   sync runner: connectors, mapping, resolution and apply, with drift protection
  Bindex.Core                       canonical model, mapping files, sandboxed expressions, identity and link resolution
  Bindex.Data                       canonical store, as-of graph queries, sync applier, hash-chained audit log
  Bindex.Connectors.Abstractions    the contract every source connector implements, plus the column profiler
  Bindex.Connectors.SqlServer       read-only SQL Server connector (catalog discovery, keyset-paged snapshots)
  Bindex.Connectors.Postgres        read-only PostgreSQL connector (read-only sessions, keyset-paged snapshots)
  Bindex.Connectors.Csv             CSV export connector (RFC 4180 reader, type inference)
  Bindex.Connectors.Rest            REST / JSON API connector, with a Microsoft Entra ID preset
tests/
  Bindex.Core.Tests                 unit tests
  Bindex.Api.Tests                  in-memory API integration tests
  Bindex.Data.Tests                 canonical store tests against a real PostgreSQL
  Bindex.Connectors.Tests           connector tests (SQL Server ones need a real server)
  Bindex.Pipeline.Tests             end-to-end sync runs with real connectors, drift and failure cases
  Bindex.DemoEstate.Tests           checks the demo data generator
tools/
  Bindex.DemoEstate                 generates the synthetic demo estate
  Bindex.LoadTest                   sync throughput and graph-scale benchmarks
  Bindex.AuditVerify                verifies an exported audit log offline
scripts/                            smoke test, backup, restore and upgrade test
web/                                React + TypeScript + Vite front end
samples/demo-estate/                synthetic, deliberately messy demo data
docs/                               guides, ADRs (docs/adr) and the pitch kit (docs/pitch)
deploy/helm/bindex/                 Helm chart for Kubernetes
compose.yaml                        local stack: PostgreSQL, API, worker, web
```

## Run it

### Option A: the whole stack in Docker

Requires [Docker Desktop](https://www.docker.com/products/docker-desktop/).

```bash
cp .env.example .env      # then edit the password
docker compose up --build
```

| Service | URL |
| --- | --- |
| Web app | http://localhost:8080 (press **Load demo: day 1**) |
| API | http://localhost:5080/api/info (endpoints: [docs/api.md](docs/api.md)) |
| PostgreSQL | localhost:5432 (user `bindex`) |

Load the demo estate into the running stack:

```bash
curl -X POST "http://localhost:5080/api/demo/sync?day=1"
curl -X POST "http://localhost:5080/api/demo/sync?day=2"   # optional: the next day's changes
```

### Option B: run from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Node.js 22](https://nodejs.org/).

```bash
# Terminal 1: database only
docker compose up postgres

# Terminal 2: API on http://localhost:5080
dotnet run --project src/Bindex.Api

# Terminal 3: web app on http://localhost:5173 (forwards /api to the API)
cd web
npm install
npm run dev
```

### Option C: Kubernetes

A Helm chart is in `deploy/helm/bindex`. See [docs/install.md](docs/install.md) for values, production settings and upgrades.

## Connecting your own sources

Open **Sources** in the web app (or use the API in [docs/api.md](docs/api.md)) to register a CSV file, PostgreSQL or SQL Server database with its mapping. Connection strings stay out of the database: set them as environment variables named after the source's connection key, for example `Sources__camera_ops`.

![The Sources page with a paused source and its reason](docs/images/sources.png)

## Mapping files

Each source is described by a YAML mapping file. See [docs/mapping.md](docs/mapping.md) and the demo mappings in `samples/demo-estate/mappings`.

## Identity and link resolution

How records from different sources become one entity, and how links are resolved without guessing: [docs/resolution.md](docs/resolution.md).

## Review and hidden links

Anything Bindex could not decide with certainty (an identifier two entities share, a link to something no source describes) waits on the **Review** page until a later sync clears it or you dismiss it. The same page can scan your sources for columns that look like undeclared references: [docs/discovery.md](docs/discovery.md).

![The Review page with open conflicts and suggested hidden links](docs/images/review.png)

## Sync and audit log

How each sync is applied as versions, and how the audit log detects tampering: [docs/sync-and-audit.md](docs/sync-and-audit.md).

## Demo data

A deliberately messy demo estate (SQL Server, PostgreSQL and CSV sources plus an answer key) lives in [`samples/demo-estate`](samples/demo-estate/README.md). Load it with `docker compose --profile demo up -d`.

## Sign-in

The first visit to the web app asks you to create the first administrator. Roles, sessions and lockout are described in [docs/security.md](docs/security.md).

## Develop

```bash
dotnet build Bindex.slnx       # build everything
dotnet test Bindex.slnx        # run all tests
cd web && npm run lint         # lint the front end
```

Database tests need a PostgreSQL server and are skipped without one. To run them, point `BINDEX_TEST_POSTGRES` at a user that can create databases (Git Bash):

```bash
docker compose up -d postgres
BINDEX_TEST_POSTGRES="Host=localhost;Username=bindex;Password=change-me;Database=postgres" dotnet test Bindex.slnx
```

SQL Server connector tests work the same way with `BINDEX_TEST_SQLSERVER` (for example, the demo SQL Server from `docker compose --profile demo up -d`):

```bash
BINDEX_TEST_SQLSERVER="Server=localhost,1433;User Id=sa;Password=Demo-Passw0rd!;TrustServerCertificate=true" dotnet test Bindex.slnx
```

Database schema changes are EF Core migrations in `src/Bindex.Data/Migrations`:

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/Bindex.Data --output-dir Migrations
```

The API applies pending migrations on start-up when `Bindex:Database:MigrateOnStartup` is `true` (the Docker stack sets it).

- Package versions live in one place: `Directory.Packages.props`.
- Shared build settings (target framework, nullable, warnings as errors) live in `Directory.Build.props`.
- Every push and pull request runs CI: .NET build and tests, web lint and build, container image builds, and an end-to-end smoke test against the built images.

### End-to-end smoke test

`scripts/smoke-test.sh` checks a running install from the outside: it signs in (or completes first-run setup), loads both demo days, and checks the overview counts, search, graph, effective access, timeline, every report, the leaver findings, the audit chain and cross-site protection. It needs only bash and curl, so it runs in Git Bash too.

```bash
docker compose up -d --build postgres api
bash scripts/smoke-test.sh
```

Run it against a fresh install with the demo enabled (the default in `compose.yaml`). Settings: `BINDEX_URL`, `BINDEX_SMOKE_USER`, `BINDEX_SMOKE_PASSWORD`, `BINDEX_READY_TIMEOUT`.

## Changelog

What has been built so far, grouped by area: [CHANGELOG.md](CHANGELOG.md).

## Design principles

- **Read-only and non-invasive:** Bindex never writes to customer sources.
- **Prefer "unknown" to "wrong":** inferred links show their evidence, and uncertain ones wait for review.
- **Self-hosted first:** one command to install; customer data never leaves their network.

## Contributing, security and licence

- How to branch, commit and release: [CONTRIBUTING.md](CONTRIBUTING.md).
- Report vulnerabilities privately: [SECURITY.md](SECURITY.md).
- Copyright © 2026–2027 Jainil Tailor. All rights reserved: see [LICENSE](LICENSE). The licence model will be decided before any public release.
