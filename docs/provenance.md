# Provenance: "why is this here?"

Every entity, relationship and grant in Bindex can show the source rows behind it.

## How it is stored

| Table | Holds |
| --- | --- |
| `source_records` | One row per (source, object, row key) that Bindex has read |
| `evidence` | Links an owner (entity, edge or grant) to the source records that support it |

One source row can describe several entities. A camera row, for example, yields the device, the model it runs and its site. That is why entities are tied to rows through `evidence`, exactly like links, rather than through a single column.

Evidence is only ever added. A sync writes evidence for owners and rows it has not seen together before, so a steady estate costs no writes.

Sources that appear in mapped data but were never registered (the demo loader, for example) are recorded with kind `unregistered` and stay disabled. Registering a source with the same name later adopts that row, so its history is kept.

## API

| Endpoint | Returns |
| --- | --- |
| `GET /api/entities/{id}/sources` | The source rows that describe the entity |
| `GET /api/edges/{id}/evidence` | Derivation, confidence, rule and source rows for one relationship |
| `GET /api/grants/{id}/evidence` | The same for one grant |

## Web app

The entity page has a **Why is this here?** card. It lists the entity's source rows, and every relationship and grant around it. Open one to see how it was derived, how confident Bindex is, and the rows behind it.
