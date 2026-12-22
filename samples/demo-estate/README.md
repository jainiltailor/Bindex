# Demo estate

A synthetic, deliberately messy set of source systems used for development, testing and demos. No real organisation's data is used. Everything here is generated from a fixed seed, so the files are identical on every machine.

## The story

A company runs AI vision cameras across four UK sites. Three systems describe the same people and devices, each in its own way, with no binding tables between them:

| Source | Engine | File | Contents |
| --- | --- | --- | --- |
| Camera operations | SQL Server | `data/camera_ops.sqlserver.sql` | `cam.Cameras` (507 rows), `cam.ModelDeployments` (model history) and `cam.ConsoleSessions` (825 operator sign-ins over two weeks) |
| HR export | CSV | `data/hr_export.csv` | 200 people: email, department, manager, status, directory login |
| Access control | PostgreSQL | `data/access_control.postgres.sql` | `ac.groups` (nested by name), `ac.group_members` (by login), `ac.grants` |

## Console sign-ins

`cam.ConsoleSessions` logs every operator sign-in to a camera's live view, keyed by camera serial and the operator's email as typed. The camera mapping turns each row into an activity event, and Bindex infers a `USES` link for anyone active on the same camera on 5 or more days in 30. The data is built so the demo shows:

- assigned operators using their own cameras most days;
- at least 5 people regularly using cameras nobody assigned to them, found only through activity;
- leavers who still sign in after their leave date.

Sessions use their own random stream, so adding them changed no other demo data.

## Deliberate problems

- **No shared keys:** cameras name their operator by email, the access system names people by directory login (`CORP\jsmith`), and only the HR export holds both.
- **Inconsistent formats:** MAC addresses in three styles (`00:16:3E:…`, `00-16-3e-…`, `0016.3e…`), emails in mixed letter case, some with trailing spaces, logins in mixed case, serials in lower case inside grants.
- **Re-registrations:** 4 cameras were entered twice (same MAC, `-OLD` suffix). They are the same device.
- **Serial typos:** 3 different devices share a serial number with another camera. Only the MAC tells them apart.
- **Unassigned devices:** about 3% of cameras have no operator.
- **Stale access:** some leavers still belong to groups and hold direct camera grants.

## Day 2

`data/camera_ops_day2.sqlserver.sql` and `data/hr_export_day2.csv` describe the next day: model upgrades on some cameras, 5 cameras removed, 3 people who left and 2 new hires. They exist to test change detection and the audit log.

## Ground truth

The answer key, keyed by canonical identity (user = lower-case email, device = lower-case 12-digit MAC, application = `name@version`, group = name, site = `site:<code>`):

| File | What it lists |
| --- | --- |
| `data/ground_truth_identities.csv` | Which source records belong to the same real entity |
| `data/ground_truth_links.csv` | Every true relationship and grant (`ASSIGNED_TO`, `RUNS`, `LOCATED_AT`, `MEMBER_OF`, `GRANT`) with the kind of evidence that supports it |
| `data/ground_truth_day2_changes.csv` | Every change the day-2 sync must detect |

Matching accuracy and inferred-link precision are measured against these files.

## Mappings

`mappings/` holds one mapping file per source (`camera_ops.yaml`, `hr_export.yaml`, `access_control.yaml`). Applied to the demo data, the camera mapping reproduces every `ASSIGNED_TO`, `RUNS` and `LOCATED_AT` link in the ground truth exactly; users and devices in the access control system are reached through the `login` and `serial` match keys.

## Load the demo sources

```bash
docker compose --profile demo up -d
```

| Service | Connection |
| --- | --- |
| SQL Server (`CameraOps`) | `localhost,1433`, user `sa`, password from `DEMO_SQLSERVER_PASSWORD` |
| PostgreSQL (`access_control`) | `localhost:5433`, user `demo`, password from `DEMO_POSTGRES_PASSWORD` |
| HR export | read `data/hr_export.csv` directly |

Apply day 2 to SQL Server:

```bash
docker compose exec demo-sqlserver /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$DEMO_SQLSERVER_PASSWORD" -C -i /dev/stdin < samples/demo-estate/data/camera_ops_day2.sqlserver.sql
```

## Regenerate

```bash
dotnet run --project tools/Bindex.DemoEstate -- --out samples/demo-estate/data --seed 42
```

A different `--seed` produces a different estate with the same shape. Tests in `tests/Bindex.DemoEstate.Tests` check that the output is deterministic and that the problems above are present.
