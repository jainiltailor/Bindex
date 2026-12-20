# ADR 0002: A temporal canonical graph with provenance

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

Bindex must answer "who could do what, on which device, and why" both now and at any past moment, and must show where every fact came from. Sources change all the time, and some delete rows without a trace.

## Decision

The canonical store keeps history by closing and opening versions instead of updating rows:

| Table | Holds |
| --- | --- |
| `entities` | The stable identity of each user, device, application, group or resource: type plus a normalised strong key |
| `entity_versions` | An entity's display name, status and JSON attributes for one period (`valid_from` to `valid_to`) |
| `edges` | A relationship for one period, with its derivation (explicit, implied, inferred, suggested, manual) and confidence |
| `grants` | A permission for one period: principal, privilege, resource, scope and the group it was inherited through |
| `source_records` | Every extracted source row with a hash, so unchanged rows are skipped and facts trace back to rows |
| `evidence` | Which source records support an entity, edge or grant |
| `audit_events` | Append-only change events, each hash-chained to the previous one |

A row with no `valid_to` is current. Partial unique indexes guarantee at most one current version per entity, edge and grant. Reading "as of" a moment selects rows where `valid_from <= t < valid_to`.

## Consequences

- Nothing is lost when a source changes, and the UI can show the graph at any past date.
- Writes are slightly more work: a change is a close plus an insert.
- The audit log will grow fastest. Retention archives old events to verified files and removes them (see docs/sync-and-audit.md); monthly table partitioning can be added later if delete batches become too slow.
