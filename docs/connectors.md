# Connectors

Every source type implements `IConnector` (`src/Bindex.Connectors.Abstractions`):

| Method | Purpose |
| --- | --- |
| `TestConnectionAsync` | Confirms the source is reachable with the configured account; never throws for a bad connection, it reports the reason |
| `DiscoverSchemaAsync` | Reads the catalog: objects, columns, primary keys, declared foreign keys and row counts |
| `ExtractSnapshotAsync` | Streams every row of one object, page by page |

## SQL Server

**Account:** create a login with read-only access to the source database only:

```sql
CREATE LOGIN bindex_reader WITH PASSWORD = '<strong password>';
USE CameraOps;
CREATE USER bindex_reader FOR LOGIN bindex_reader;
ALTER ROLE db_datareader ADD MEMBER bindex_reader;
GRANT VIEW DEFINITION TO bindex_reader;  -- needed to read keys and foreign keys from the catalog
```

**What it runs:** only `SELECT` statements, built in `SqlText`:

| Purpose | Statement |
| --- | --- |
| Connection test | `SELECT @@VERSION;` |
| Discovery | Three catalog queries over `sys.objects`, `sys.columns`, `sys.indexes`, `sys.foreign_keys` and `sys.partitions` |
| Snapshot, tables with a primary key | `SELECT TOP (@pageSize) <columns> FROM <table> WHERE <key> > @k0 ORDER BY <key>;` (keyset paging, so each page is an index seek) |
| Snapshot, objects without a key | One streamed `SELECT <columns> FROM <object>;` |

Every statement is logged at Information level and runs with a timeout (30 seconds by default). Connections identify themselves as application `Bindex` with read-only intent, so DBAs can see and route them.

## PostgreSQL

**Account:** a role with `CONNECT` on the database, `USAGE` on the schemas and `SELECT` on the tables:

```sql
CREATE ROLE bindex_reader LOGIN PASSWORD '<strong password>';
GRANT CONNECT ON DATABASE access_control TO bindex_reader;
GRANT USAGE ON SCHEMA ac TO bindex_reader;
GRANT SELECT ON ALL TABLES IN SCHEMA ac TO bindex_reader;
```

**Safety:** every session starts with `default_transaction_read_only=on`, so even a mistaken statement cannot write.

**What it runs:** `SELECT version();`, three catalog queries over `pg_class`, `pg_attribute` and `pg_constraint`, and for snapshots `SELECT <columns> FROM <table> WHERE (<key>) > (@k0, ...) ORDER BY <key> LIMIT @pageSize;`. Row counts come from the planner's estimate and are empty until the table has been analysed.

## CSV

One file is one source object, named after the file. The first line is the header. Fields follow RFC 4180 (quotes, doubled quotes, line breaks inside quotes). Values are returned exactly as written, without trimming, so the profiler sees the real mess.

Rows are identified by the configured key columns (for example `employee_id`), or by their 1-based row number when none are configured. Row numbers change when rows are inserted, so configure a key whenever the file has one.

## Column profiling

`ColumnProfiler` reads up to 10,000 rows from any connector and reports, per column:

| Measure | Use |
| --- | --- |
| Null rate | Spot optional columns |
| Distinct ratio, candidate key | Spot identifiers (every value unique, none missing) |
| Pattern shares | Email, MAC address, IPv4, UUID, whole number, decimal, date, serial number, directory login |

Values are compared after trimming and ignoring letter case. A column whose values match one pattern at 90% or more has a *dominant pattern*, which the mapping screen uses to suggest what the column is.

## REST / JSON APIs

Kind `rest` reads JSON APIs: SaaS directories, device-management platforms, internal services. No new code is needed per product: settings describe the collections, and the mapping file does the rest.

```json
{
  "base_url": "https://graph.microsoft.com/v1.0/",
  "max_pages": 10000,
  "objects": [
    {
      "name": "users",
      "path": "users?$select=id,mail,displayName,accountEnabled",
      "items_path": "value",
      "key": ["id"],
      "next_link_path": "@odata.nextLink"
    },
    {
      "name": "devices",
      "path": "deviceManagement/managedDevices",
      "items_path": "value",
      "key": ["id"],
      "next_link_path": "@odata.nextLink"
    }
  ]
}
```

| Setting | Meaning |
| --- | --- |
| `base_url` | API root. Must be `https://` (`allow_http: true` exists for local testing only) |
| `objects[].name` | The source object name used in the mapping |
| `objects[].path` | Path and query, relative to `base_url` |
| `objects[].items_path` | Dot path to the array of items in each response (`value`, `data.items`). Empty if the response is the array |
| `objects[].key` | Fields that identify an item. Nested fields use dots (`device.serial`) |
| `objects[].next_link_path` | Dot path to the next page's URL (`@odata.nextLink`, `links.next`). Omit for single-page APIs |
| `max_pages` | Safety stop per collection (default 10,000) |

**Authentication:** set `connectionRef` (for example `Sources:directory`), and put a bearer token in that configuration key (`Sources__directory`). Bindex sends it as `Authorization: Bearer <token>`. Without a `connectionRef`, requests carry no credentials. Tokens that expire need refreshing outside Bindex, for example by a small job that updates the secret.

**Safety:**
- Only GET requests are ever sent.
- Next-page links are followed only on `base_url`'s own scheme, host and port, so the token can never be sent to another site.
- Every request has a timeout.

**Columns:** nested objects become dotted columns (`manager.id`, `site.code`). Arrays are kept as JSON text. Numbers become integers or decimals, and `true`/`false` become booleans. Discovery reads the first page of each collection and infers columns and types from up to 200 items.

## Microsoft Entra ID

A ready-made source (kind `entra`) reads Microsoft Entra ID through Microsoft Graph, read-only, with an app registration and the client credentials grant. It reads:

| Object | Graph request | Notes |
| --- | --- | --- |
| `users` | `GET /users` | id, user principal name, mail, names, enabled, department, job title |
| `groups` | `GET /groups` | id, name, mail, security-enabled |
| `group_members` | `GET /groups/{id}/members` for every group | adds `parent.id` and `parent.displayName` (the group) |
| `app_role_assignments` | `GET /users/{id}/appRoleAssignments` for every user | which enterprise apps each person holds a role in; turn off with `include_app_role_assignments: false` |
| `sign_ins` | `GET /auditLogs/signIns` | only with `include_sign_ins: true` |

Every request follows `@odata.nextLink` paging. The client secret is only sent to the token endpoint, and the access token only to Graph. The token is cached and renewed a minute before it expires.

**Setup:**

1. In the Entra admin centre, register an application and create a client secret.
2. Under **API permissions**, add these **Application** permissions for Microsoft Graph, then grant admin consent:
   - `User.Read.All` and `GroupMember.Read.All`
   - `Application.Read.All` (app role assignments)
   - `AuditLog.Read.All` (sign-in logs; needs an Entra ID P1 or P2 licence)
3. Put the secret in an environment variable, for example `Sources__entra_id=<client-secret>`.
4. Add the source:

```json
{
  "name": "entra_id",
  "kind": "entra",
  "connectionRef": "Sources:entra_id",
  "settings": { "tenant_id": "contoso.onmicrosoft.com", "client_id": "<application-id>", "include_sign_ins": false },
  "mappingYaml": "...",
  "scheduleMinutes": 60
}
```

`samples/demo-estate/mappings/entra_id.yaml` is a complete mapping. It keys people by email, so they merge with HR and other sources, and keeps the Entra object ID as a match key for memberships and role assignments. For national clouds, set `graph_base_url` and `authority_host`.

### Fan-out objects on any REST source

Generic REST sources can do the same: an object with `for_each` requests its `path` once per row of another object, filling `{field}` placeholders from that row. `parent_fields` copies the parent's fields into each item as `parent.<field>`.

```json
{ "name": "team_members", "path": "teams/{id}/members", "items_path": "data", "key": ["parent.id", "id"],
  "for_each": "teams", "parent_fields": ["id", "name"] }
```
