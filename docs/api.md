# HTTP API

All endpoints are under `/api` and return JSON. Enum values (entity types, derivations) are strings. Times are ISO 8601 in UTC. In development the OpenAPI document is served at `/openapi/v1.json`.

## Entities

| Method and path | Returns |
| --- | --- |
| `GET /api/entities?q=&type=&limit=` | Current entities whose name or key contains `q` (case-insensitive), optionally one `type` (`User`, `Device`, `Application`, `Group`, `Resource`). Default limit 50, maximum 200 |
| `GET /api/entities/{id}?asOf=` | One entity now, or as it stood at `asOf` |
| `GET /api/entities/{id}/graph?depth=&maxNodes=&asOf=` | The neighbourhood: nodes and edges up to `depth` hops (1 to 3, default 1), capped at `maxNodes` (default 200, maximum 500). `truncated` is true when the cap was hit |
| `GET /api/entities/{id}/grants?asOf=` | Grants where the entity is the principal or the resource, with both ends described |
| `GET /api/entities/{id}/timeline?limit=` | Audit events for the entity and every edge or grant that touches it, newest first |

## Audit log

| Method and path | Returns |
| --- | --- |
| `GET /api/audit?limit=&beforeId=&eventType=` | Events newest first. For the next page, pass the last `id` you received as `beforeId` |
| `GET /api/audit/verify` | `{ isValid, eventsChecked, firstBrokenEventId }` after recomputing the whole hash chain |

## Health and info

| Method and path | Returns |
| --- | --- |
| `GET /api/health/live` | 200 while the process runs |
| `GET /api/health/ready` | 200 when the database is reachable, otherwise 503 |
| `GET /api/info` | Product name, version and environment |

## Demo

`POST /api/demo/sync?day=1` loads the built-in demo estate through the real pipeline (map, resolve, sync); `day=2` applies the next day's changes. It exists only when `Bindex:Demo:Enabled` is `true`. The Docker stack turns it on by default (`BINDEX_DEMO_ENABLED`); turn it off for real installs.

```bash
curl -X POST "http://localhost:5080/api/demo/sync?day=1"
curl "http://localhost:5080/api/entities?type=device&q=NTG-01-CAM-002"
```
