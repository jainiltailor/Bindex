# ADR 0003: Graph queries stay in PostgreSQL

- **Status:** Accepted
- **Date:** 2026-12-21

## Context

Bindex shows the neighbourhood of any entity (one or two hops) and offers search across names and keys. Graph-shaped data often leads teams to add a graph database, or the Apache AGE extension, for these reads. That would mean a second store to install, back up, upgrade and keep consistent with the temporal tables and the audit chain.

We needed evidence on whether PostgreSQL alone holds up at a realistic large-estate size, including bad cases like a single site holding hundreds of thousands of devices.

## Decision

Keep PostgreSQL as the only store, including for graph reads. Neighbourhood walks stay as bounded hop-by-hop queries over `edges`, and search uses `pg_trgm` GIN indexes.

The benchmark in docs/performance.md (958,000 entities, about 10 million relationships, a 300,000-device hub, 2 vCPUs) put every neighbourhood query under 40 ms at p95 and every search under 250 ms, once two changes were in place:

1. Each hop reads at most a fixed number of edges per remaining node slot, so hubs cost no more than ordinary nodes.
2. Search uses trigram indexes on current display names and canonical keys.

## Consequences

- One database to run, back up and upgrade, as ADR 0001 intended.
- Deep path queries (for example, "every route from this user to that server at any depth") are not offered. If they are needed later, a recursive CTE with a depth bound is the first thing to try. A graph store would be considered only if that fails on real data.
- Neighbourhood results at hubs are a sample of the hub's edges, marked as truncated. The UI already tells the user to narrow the view.
- `pg_trgm` is a standard contrib extension. Managed PostgreSQL services include it, but the migration needs permission to create extensions.
