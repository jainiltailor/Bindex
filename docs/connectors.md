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
