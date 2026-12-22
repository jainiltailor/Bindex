# Installing Bindex

Bindex runs inside your own network. Choose Docker Compose for a single server, or the Helm chart for Kubernetes.

## Requirements

| | Minimum | For about 1M source rows |
| --- | --- | --- |
| CPU | 2 cores | 4 cores |
| Memory | 4 GB | 16 GB (mostly the worker) |
| PostgreSQL | 16 or later | managed or replicated |
| Network | read-only access from Bindex to each source | same |

## Option 1: Docker Compose (one server)

```bash
git clone <your copy of the repository> bindex && cd bindex
cp .env.example .env        # set POSTGRES_PASSWORD, and BINDEX_ADMIN_USER / BINDEX_ADMIN_PASSWORD for the first admin
docker compose up -d --build
```

Open `http://<server>:8080`. The API applies database migrations on start-up. Put a TLS-terminating reverse proxy in front for anything beyond a trial.

## Option 2: Helm (Kubernetes)

Images are published to GitHub Container Registry when a version tag (`v0.2.0`) is pushed. The release workflow builds `bindex-api`, `bindex-worker` and `bindex-web`.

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

## Upgrading

Install the new version (`docker compose up -d --build`, or `helm upgrade`). The API applies any new migrations on start-up. Back up the database first: `pg_dump -Fc bindex > bindex-$(date +%F).dump`.
