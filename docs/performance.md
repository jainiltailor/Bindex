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
