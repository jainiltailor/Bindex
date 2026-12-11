# ADR 0001: PostgreSQL as Bindex's own data store

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

Bindex is self-hosted: every customer runs their own copy, so its own database ships inside the product. It must store a graph (entities, edges, grants) with history, flexible per-customer attributes, and a large append-only audit log.

## Decision

Use PostgreSQL alone, with relational tables for the graph, JSONB for customer-specific attributes, and monthly partitions for the audit log.

## Reasons

- **Free to redistribute:** PostgreSQL's licence allows bundling. SQL Server Express caps each database at 10 GB.
- **One store to run:** customers operate a single database, not a relational one plus a graph one.
- **Good enough for traversal:** the UI always starts from one entity and goes 1 to 2 hops, which recursive CTEs with adjacency indexes handle well.
- **Upgrade path:** if measurements show deep traversal is too slow, the Apache AGE extension adds openCypher queries without changing databases.

## Consequences

- Graph queries are written in SQL, not a graph query language.
- A benchmark at 1M entities and 10M edges decides whether AGE or a dedicated graph database is ever needed.
- Customer source databases can still be SQL Server, PostgreSQL or files; this decision covers only Bindex's own store.
