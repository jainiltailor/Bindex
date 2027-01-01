# Installing Bindex

Bindex runs inside your own network. Choose Docker Compose for a single server, or the Helm chart for Kubernetes.

## Requirements

| | Minimum | For about 1M source rows |
| --- | --- | --- |
| CPU | 2 cores | 4 cores |
| Memory | 4 GB | 16 GB (mostly the worker) |
| PostgreSQL | 16 or later | managed or replicated |
| Network | read-only access from Bindex to each source | same |

The migrations enable the standard `pg_trgm` extension for fast search. On managed PostgreSQL, the database user that runs migrations needs permission to create extensions (most services allow `pg_trgm` for the database owner).

## Option 1: Docker Compose (one server)

```bash
git clone <your copy of the repository> bindex && cd bindex
cp .env.example .env        # set POSTGRES_PASSWORD, and BINDEX_ADMIN_USER / BINDEX_ADMIN_PASSWORD for the first admin
docker compose up -d --build
```

Open `http://<server>:8080`. The API applies database migrations on start-up. Put a TLS-terminating reverse proxy in front for anything beyond a trial.

## Option 2: Helm (Kubernetes)

Images are published to GitHub Container Registry when a version tag (for example `v1.0.0`) is pushed. The release workflow builds `bindex-api`, `bindex-worker` and `bindex-web`, tags them with the version and `latest`, and creates a GitHub release whose notes come from that version's section of `CHANGELOG.md`.

To cut a release, set the same version in `Directory.Build.props`, `web/package.json` and `deploy/helm/bindex/Chart.yaml` (`version` and `appVersion`), add a `## <version> (<date>)` section to `CHANGELOG.md`, merge, then tag `main`:

```bash
git switch main
git pull --ff-only
git tag v1.0.0
git push origin v1.0.0
```

The workflow stops before publishing anything if the tag and those files disagree.

```bash
helm install bindex deploy/helm/bindex \
  --set database.password='<strong password>' \
  --set ingress.host=bindex.example.com \
  --set bootstrapAdmin.userName=admin \
  --set bootstrapAdmin.password='<first admin password>'
```

For production, put settings in a values file:

```yaml
database:
  existingSecret: bindex-db            # Secret with the full connection string under "connection-string"
  host: postgres.prod.internal         # setting a host turns the bundled PostgreSQL off
postgres:
  enabled: false
sources:
  camera_ops: "Server=sql01;Database=CameraOps;User Id=bindex_reader;Password=...;Encrypt=True;ApplicationIntent=ReadOnly"
config:
  Policies:
    WebhookUrl: https://hooks.example.com/bindex
auditRetention:
  retentionDays: 365
  persistence:
    enabled: true
ingress:
  className: nginx
  host: bindex.example.com
  tls:
    enabled: true
    secretName: bindex-tls
```

What the chart deploys:

| Component | Default | Notes |
| --- | --- | --- |
| API | 2 replicas | Migrates the database on start-up. Sessions and keys live in PostgreSQL, so any replica can serve any user |
| Worker | 1 replica | Runs scheduled syncs, policy evaluation and audit retention. Keep it at 1 |
| Web | 2 replicas | Static files served by unprivileged nginx |
| Ingress | on | `/api` to the API, everything else to the web app |
| PostgreSQL | bundled, single instance | For evaluation only. Turn it off and point at your own database in production |

Every container runs as non-root with a read-only root filesystem, no privilege escalation and all capabilities dropped. CI runs `helm lint` and `helm template` on every pull request.

## After installing

1. Sign in as the first administrator and create accounts for your team (Admin, Mapper, Auditor, Viewer).
2. Create read-only database logins for each source. `docs/connectors.md` has the exact scripts and the queries Bindex runs.
3. Add each source in **Sources**, test the connection, and write its mapping (`docs/mapping.md`).
4. Run a sync, then open **Review**, **Findings** and **Reports**.

To check a new install end to end before connecting real sources, run `bash scripts/smoke-test.sh` against it with the demo enabled. It uses the demo data only and reports each check as PASS or FAIL. Disable the demo again (`Bindex__Demo__Enabled=false`) before going live.

## Backups

`scripts/backup.sh` writes a compressed `pg_dump` of the Bindex database and checks that it can be read back:

```bash
scripts/backup.sh                    # Docker Compose install
scripts/backup.sh --plain --out /backups   # any PostgreSQL, using PGHOST, PGPORT, PGUSER, PGPASSWORD
```

The dump holds everything Bindex stores: the graph and its history, the audit log with its hash chain, accounts (password hashes only) and the keys that protect sign-in cookies. Store it as carefully as the database itself. Schedule it with cron or a Kubernetes CronJob; a daily dump kept for 30 days suits most installs.

`scripts/restore.sh <file>` replaces the database with a backup. For Compose installs it stops the API and worker during the restore and starts them again. Restore into the same version that made the backup, or a newer one. Afterwards, open **Audit** and run **Verify** to confirm the chain is intact.

## Upgrading

1. Back up: `scripts/backup.sh`.
2. Install the new version: `docker compose pull && docker compose up -d` (or `--build` from source), or `helm upgrade`.
3. The API applies any new migrations on start-up. Watch its log for `Applying migration`.
4. Open **Audit** and run **Verify**.

Migrations only add to the schema. Every change to Bindex is checked in CI with `scripts/upgrade-test.sh`: it starts the previous version on a fresh database, loads the demo, upgrades to the new version on the same database, and fails unless every count is unchanged, the audit chain still verifies up to the head recorded before the upgrade, and a further sync still works. You can run it yourself between any two versions:

```bash
PGPASSWORD=... scripts/upgrade-test.sh v1.0.0 v1.1.0
```

To go back after a failed upgrade, reinstall the previous version and restore the backup from step 1.

## Diagnostics for support

Administrators can download a diagnostics bundle from **Accounts → Support**, or from `GET /api/admin/diagnostics`. The zip holds:

| File | Contents |
| --- | --- |
| `version.json` | Bindex, .NET and OS versions, uptime, environment, sign-in mode |
| `health.json` | Every health check and its result |
| `configuration.json` | Bindex, connection, logging and ASP.NET Core settings. Passwords, secrets, tokens, webhook URLs, connection strings and source keys are replaced with `[redacted]` |
| `migrations.json` | Applied and pending database migrations |
| `sources.json` | Each source's kind, schedule, last sync, status and last error (no mappings, no connection details) |
| `counts.json` | Row counts per table |
| `logs.txt` | The last 2,000 log lines (Information and above) since the API started |

Every file is scrubbed again on the way out: any configured secret value, and any `Password=` in a connection string, is redacted wherever it appears, including in log lines. The bundle never contains graph data, audit events, accounts, password hashes or keys.
