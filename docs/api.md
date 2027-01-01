# HTTP API

All endpoints are under `/api` and return JSON. Enum values (entity types, derivations) are strings. Times are ISO 8601 in UTC. In development the OpenAPI document is served at `/openapi/v1.json`.

## Sign-in and accounts

All endpoints need a signed-in user (see `docs/security.md`), except health, info and the first four below.

| Endpoint | What it does |
| --- | --- |
| `GET /api/auth/status` | `{ setupRequired, mode }`: whether the first administrator still has to be created |
| `POST /api/auth/setup` | `{ userName, displayName, password }`: creates the first administrator and signs in. 409 once any account exists |
| `POST /api/auth/login` | `{ userName, password }`: signs in (sets the session cookie). 401 with one generic message on any failure |
| `POST /api/auth/logout` | Ends the session |
| `GET /api/auth/me` | The signed-in account: id, user name, display name, role |
| `GET /api/users` | Admin: every account with role, status, lock and last sign-in |
| `POST /api/users` | Admin: `{ userName, displayName, password, role }` |
| `PATCH /api/users/{id}` | Admin: any of `{ role, isDisabled, displayName }` |
| `POST /api/users/{id}/password` | Admin: `{ password }`; also unlocks the account and ends its sessions |

## Entities

| Method and path | Returns |
| --- | --- |
| `GET /api/entities?q=&type=&limit=` | Current entities whose name or key contains `q` (case-insensitive), optionally one `type` (`User`, `Device`, `Application`, `Group`, `Resource`). Default limit 50, maximum 200 |
| `GET /api/entities/{id}?asOf=` | One entity now, or as it stood at `asOf` |
| `GET /api/entities/{id}/graph?depth=&maxNodes=&asOf=` | The neighbourhood: nodes and edges up to `depth` hops (1 to 3, default 1), capped at `maxNodes` (default 200, maximum 500). `truncated` is true when the cap was hit |
| `GET /api/entities/{id}/grants?asOf=` | Grants where the entity is the principal or the resource, with both ends described |
| `GET /api/entities/{id}/access?asOf=` | Effective access for a user or group: every group it belongs to (including groups nested in groups) and every grant it can use, each with `via` (the chain of groups, nearest first; empty for a direct grant) and `wildcard` (true for grants on a covers-everything resource such as `site:*`). `truncated` is true if nesting deeper than 16 levels was cut off |
| `GET /api/entities/{id}/holders?type=&asOf=` | Who can reach a resource: every entity holding a grant on it, directly, through nested groups, or through a covering wildcard such as `site:*`. Optionally only one `type` (for example `User`) |
| `GET /api/entities/{id}/timeline?limit=` | Audit events for the entity and every edge or grant that touches it, newest first (native activity is listed separately) |
| `GET /api/entities/{id}/activity?limit=` | Native activity (sign-ins, check-outs) where the entity was the actor or the target, newest first by when it happened, with the other side's name, the source and the event details |

## Audit log

| Method and path | Returns |
| --- | --- |
| `GET /api/audit?limit=&beforeId=&eventType=` | Events newest first. For the next page, pass the last `id` you received as `beforeId` |
| `GET /api/audit/verify?expectedHeadId=&expectedHeadHash=` | `{ isValid, eventsChecked, firstBrokenEventId, anchorEventId, head, problem }` after recomputing the whole hash chain. `head` is the newest event (`eventId`, `hash`); pass a head recorded earlier to also detect removed or rewritten history (give both parameters or neither). See [sync-and-audit.md](sync-and-audit.md#anchoring-the-head) |
| `GET /api/audit/export?format=&from=&to=` | Downloads the audit log as `csv` (default) or `ndjson`, oldest first, streamed. `from` (inclusive) and `to` (exclusive) filter on when Bindex recorded the event. Every row carries `previous_hash` and `hash`, so the file can be verified offline |
| `GET /api/audit/report?from=&to=` | A report to file with an export: event counts by type and channel, first and last event id, whether the range chains correctly on its own, and whether the whole chain is intact |

## Sources

| Method and path | Does |
| --- | --- |
| `GET /api/sources` | Lists sources with status, last sync, last error and paused reason |
| `GET /api/sources/{id}` | One source, including its mapping |
| `POST /api/sources` | Registers a source: `name`, `kind` (`csv`, `postgres`, `sqlserver`), `connectionRef` (database sources), `settings` (CSV: `path`, `key_columns`), `mappingYaml`, `scheduleMinutes` (5 to 10,080), `enabled`. The mapping is validated and its `source` must equal `name`. Connection strings are never accepted |
| `PUT /api/sources/{id}` | Updates a source (name and kind are fixed). A new mapping takes a fresh schema fingerprint |
| `DELETE /api/sources/{id}` | Removes a source. Its data leaves the graph on the next sync |
| `POST /api/sources/{id}/test` | Connection test; explains which configuration key to set when the secret is missing |
| `POST /api/sources/{id}/discover` | Objects, columns and keys, a profile of each column (null rate, distinctness, patterns such as email or MAC), and the mapping's errors against the real schema |
| `POST /api/sources/{id}/resume` | Clears a pause after a person has reviewed the schema change; the current schema becomes the new baseline |
| `POST /api/sync` | Runs a full sync now and returns each source's outcome, the change counts, conflicts and review items |

Only one sync applies at a time: the worker and "sync now" queue behind a database lock.

## Review

| Method | Path | What it does |
| --- | --- | --- |
| GET | `/api/review?status=open&kind=&limit=200` | Items Bindex could not decide on: match-key conflicts, ambiguous or unresolved link endpoints, rows a mapping could not use. `status` is `open`, `dismissed` or `resolved`. |
| GET | `/api/review/summary` | Counts by kind and status. |
| POST | `/api/review/{id}/dismiss` | Hides an item. A dismissed item stays dismissed even if later syncs still see it. |
| POST | `/api/review/{id}/reopen` | Moves a dismissed item back to open. |
| POST | `/api/discovery/links?minContainment=0.8` | Scans every enabled source and suggests columns that probably refer to a unique column elsewhere. Read-only; see [discovery.md](discovery.md). |

Every sync records its review items. Items are identified by a fingerprint of their kind and content, so the same problem seen
again keeps its id and first-seen time. An open item that a later sync no longer sees is marked resolved; a resolved item that
comes back is reopened.

## Health and info

| Method and path | Returns |
| --- | --- |
| `GET /api/health/live` | 200 while the process runs |
| `GET /api/health/ready` | 200 when the database is reachable, otherwise 503 |
| `GET /api/info` | Product name, version and environment |

## Administration

All need the Admin role. Policy findings have their own endpoints, listed in `docs/policies.md`.

| Method and path | Returns |
| --- | --- |
| `GET /api/admin/diagnostics` | A support zip with secrets redacted (see `docs/install.md`) |
| `GET /api/admin/alerts` | Each alert channel: whether it is on, where it sends, and any problems with its settings |
| `POST /api/admin/alerts/{channel}/test` | Sends a test message on `webhook` or `email`; returns whether it was delivered and the error if not |

## Demo

`POST /api/demo/sync?day=1` loads the built-in demo estate through the real pipeline (map, resolve, sync); `day=2` applies the next day's changes. It exists only when `Bindex:Demo:Enabled` is `true`. The Docker stack turns it on by default (`BINDEX_DEMO_ENABLED`); turn it off for real installs.

```bash
curl -X POST "http://localhost:5080/api/demo/sync?day=1"
curl "http://localhost:5080/api/entities?type=device&q=NTG-01-CAM-002"
```

## Overview

`GET /api/overview` returns everything the dashboard shows in one call: current entity counts by type, relationship counts by type, current grants, open findings by severity, open review items, registered sources with their last sync, and the time of the most recent recorded change.

## Guided mapping

| Method | Path | Purpose |
| --- | --- | --- |
| POST | `/api/sources/{id}/suggestions` | Profile the source and suggest entity types, keys, match keys and attributes per object, plus a checked draft mapping |
| POST | `/api/sources/{id}/preview` | Run a mapping (`mappingYaml`, `limit` up to 100) over the first rows of each object and return the entities it would create |
| POST | `/api/mappings/draft` | Turn entity rules (JSON) into mapping YAML and validate it |

All three need the Mapper or Admin role. None of them writes anything.
