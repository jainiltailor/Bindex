# Performance

`tools/Bindex.LoadTest` measures the whole pipeline on synthetic data shaped exactly like the demo camera operations table and HR export, at any size.

```bash
# mapping and resolution only
dotnet run -c Release --project tools/Bindex.LoadTest -- --cameras 500000 --people 20000

# also apply to PostgreSQL: a first load, then an unchanged re-sync, in a scratch database it creates and drops
dotnet run -c Release --project tools/Bindex.LoadTest -- --cameras 250000 --people 10000 \
  --db "Host=localhost;Username=bindex;Password=change-me;Database=postgres"
```

## Measured (12 Dec 2026)

Machine: 2 vCPU, 7 GB RAM, PostgreSQL 16 on the same host, .NET 10 Release build.

| Camera rows | People | Map + resolve | First load | Unchanged re-sync | Peak memory |
| --- | --- | --- | --- | --- | --- |
| 100,000 | 5,000 | 4.5 s | 35 s | 12 s | 2.3 GB |
| 250,000 | 10,000 | 10.1 s | 96 s | 30 s | 4.1 GB |
| 500,000 | 20,000 | 19.8 s | not run (memory) | not run | 3.1 GB (map + resolve only) |

Each camera row becomes a device and three relationships (model, site, operator). A 250,000-row source therefore produces about 260,000 entities and 740,000 relationships, plus provenance and audit rows for each.

**Throughput is linear:** about 10,500 entities and relationships per second on a first load, and 33,000 per second when nothing changed. Extrapolated, 1 million camera rows take about 40 s to map and resolve, about 6.5 minutes to load the first time, and about 2 minutes to re-sync. That is inside the 15-minute target, on a machine with about 16 GB of RAM.

## What made the first load fast

A first load used to send every new row as an INSERT statement: 1.2 million rows for 100,000 cameras, taking 127 s. Large syncs (5,000 or more new rows) now write them with PostgreSQL binary `COPY`, in foreign-key order, using the EF Core model for column names and value conversions. Audit events in large batches take the same path. Smaller syncs keep ordinary inserts. A test checks that `COPY` writes exactly what the inserts would, including the audit hash chain.

## Where the time goes now

- **First load:** building tracked objects and hashing every audit event, then `COPY` and index maintenance in PostgreSQL.
- **Re-sync:** reading the current graph into memory to diff against the snapshot.

Memory grows with the size of the estate (the whole snapshot is held in memory to diff it). Streaming the diff per entity type is the next step if estates far beyond 1 million rows are needed.

## Graph scale

This measures the read side: the neighbourhood and search queries the UI calls, against an estate far bigger than the demo.

**Data** (made by `tools/Bindex.LoadTest/graph-bench.sql`):

- 958,000 entities: 300,000 users, 650,000 devices, 1,000 applications, 5,000 groups, 2,000 sites.
- About 10.05 million current relationships: each device runs an application, sits at a site and is assigned to a user; each user is in 10 groups and uses 17 applications.
- One extreme hub, `site:MEGA`, holding 300,000 devices.
- About 2.8 GB of database on disk. The machine had 2 vCPUs and 7 GB of RAM, with PostgreSQL 17 on default settings.

**How to run it:**

```bash
createdb bindex_bench
# start the API once against bindex_bench with Bindex__Database__MigrateOnStartup=true, then stop it
psql -v ON_ERROR_STOP=1 -d bindex_bench -f tools/Bindex.LoadTest/graph-bench.sql
dotnet run -c Release --project tools/Bindex.LoadTest -- --graph-bench "Host=localhost;Database=bindex_bench;Username=...;Password=..."
```

The tool samples 40 entities of each type and times each query, with the UI's default cap of 200 nodes. Times are in milliseconds, on a warm cache.

| Query | Before p50 | Before p95 | After p50 | After p95 |
| --- | --- | --- | --- | --- |
| Neighbourhood, depth 2, user | 61 | 360 | 11 | 30 |
| Neighbourhood, depth 2, device | 405 | 513 | 10 | 13 |
| Neighbourhood, depth 1, group (hub) | 43 | 47 | 10 | 16 |
| Neighbourhood, depth 1, application (hub) | 17 | 34 | 9 | 13 |
| Neighbourhood, site with 300,000 devices | 468 | 486 | 4 | 6 |
| Search "Hannah Patel" | 675 | 697 | 10 | 13 |
| Search "CAM-00123" | 675 | 705 | 8 | 10 |
| Search "smith" (thousands of matches) | 626 | 750 | 175 | 211 |
| Search with no match | 729 | 800 | 1 | 1 |

Every query is well under the 2-second target. On a cold cache, the first query to touch a part of the graph can take up to about 2 s while PostgreSQL reads pages from disk. After that, the times above hold.

**What changed:**

- **Hop limit.** Each hop of a neighbourhood walk used to fetch every edge of the frontier and only then trim to the node cap. A hub with 300,000 devices meant reading 300,000 edges to show 200 nodes. Each hop now asks for at most four edges per remaining node slot (plus a small margin), so a hub costs the same as any other node. When the limit is hit, the result is marked truncated, and the UI already says so.
- **Trigram search indexes.** Search matches names and keys with `ILIKE '%term%'`, which had to scan every current version. Migration `AddSearchIndexes` enables `pg_trgm` and adds GIN trigram indexes on current display names and canonical keys. Name and key matches are found separately, then combined. Very common terms such as "smith" are still slower because thousands of rows match, but they stay well inside the target.

The decision not to add a graph database is recorded in [ADR 0003](adr/0003-graph-queries-stay-in-postgresql.md).
