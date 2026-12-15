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
