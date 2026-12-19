# Sync and audit log

Each sync turns the latest snapshot of every source into the canonical store, records what changed, and writes each change to a tamper-evident audit log. A sync is one database transaction: it is recorded completely or not at all.

## What a sync does

1. **Entities:** new ones are added, changed ones get a new version (the old version is closed, never overwritten), and ones that reappear are restored.
2. **Missing entities:** an entity missing from a snapshot counts a miss. It is removed once it has been missing for `RemoveAfterMissedSyncs` consecutive syncs (default 1). Until then it and its links are kept, so a source that briefly fails to export doesn't wipe the graph.
3. **Edges and grants:** links that are no longer present are closed; new ones are opened. A changed link (a camera moving from one model version to another) is a close plus an open, so both versions stay readable.
4. **Removals last:** an entity is removed only after its links have been closed, each with its own event.

Applying the same snapshot twice changes nothing and writes no events.

## Scheduled syncs

Sources are registered in the `sources` table: kind (`sqlserver`, `postgres` or `csv`), mapping YAML, schedule in minutes, and non-secret settings (a CSV file's path and key columns).

**Secrets are never stored in the database.** A source's `connection_ref` names a configuration key, such as `Sources:camera_ops`, and the connection string is supplied as an environment variable (`Sources__camera_ops`) or from a secret store.

The worker checks every 30 seconds (`Bindex:SyncScheduler:PollIntervalSeconds`). When any source is due, it runs one full sync across every enabled source: extract every mapped object, map, resolve all sources together, apply. Sources registered earlier are trusted more when values disagree.

Two safety rules protect the graph:

| Situation | What happens |
| --- | --- |
| A source fails (unreachable, file missing, secret not set) | Nothing is applied this run; the source records the error. A missing source must never look like deleted data. |
| The columns a mapping reads were renamed, dropped or retyped | The source is **paused** with the reason and nothing is applied until a person reviews the mapping and resumes it. Unrelated new columns do not pause anything. |

Drift is detected with a fingerprint: a hash of the object, name and declared type of exactly the columns the mapping reads.

## Audit events

| Event | When |
| --- | --- |
| `entity_added`, `entity_restored` | An entity appears, or reappears after removal |
| `entity_changed` | Display name, status or attributes changed (before and after are both stored) |
| `entity_removed` | Missing for the configured number of syncs |
| `edge_added`, `edge_removed` | A relationship opens or closes |
| `grant_added`, `grant_removed` | A permission opens or closes |

These are **observed** events: Bindex saw the difference between two syncs, so `occurred_at` is the sync time. Events read from a source's own activity log (sign-ins, for example) will be a separate **native** channel.

## Tamper evidence

Every event stores the hash of the previous event and its own hash:

```text
hash = SHA-256( previous_hash || occurred_at || observed_at || channel || event_type || subject || before || after || source || actor )
```

JSON is hashed in a fixed form (keys sorted, no whitespace) and times at microsecond precision, so values read back from PostgreSQL hash identically. Appends take a database lock, so two writers can never fork the chain.

`AuditLog.VerifyAsync` recomputes the chain and reports the first event that doesn't match. Editing an event breaks that event; deleting one breaks the event after it.

## Measured on the demo estate

Day 1 records all 723 entities, every link and all 57 grants. Day 2 then detects exactly the changes in `ground_truth_day2_changes.csv`:

| Change | Detected |
| --- | --- |
| Cameras removed | 5 of 5 |
| People who left (Active to Leaver) | 3 of 3 |
| New hires | 2 of 2 |
| Model upgrades (old RUNS edge closed, new one opened) | all, with the right before and after versions |
| Other closed links | only those of removed cameras |

The graph can still be read as it stood on day 1: an upgraded camera shows its old model at day-1 times and its new model now.

## Exporting and verifying offline

Auditors usually want the log outside the product. Bindex exports it as CSV (for spreadsheets) or NDJSON (for tools), from the API (`GET /api/audit/export`) or the web app's home page. Each row includes the event's `previous_hash` and `hash`.

That makes an export verifiable **without access to Bindex**:

```bash
dotnet run --project tools/Bindex.AuditVerify -- bindex-audit-20260105T090000Z.ndjson
```

```text
Records checked : 2657
Anchor hash     : 0000000000000000000000000000000000000000000000000000000000000000
Last hash       : 9303a8c3...
RESULT          : VALID
```

The tool recomputes every hash and checks that each event points at the one before it. Edited, inserted or deleted rows are reported as `BROKEN at event N`, and the tool exits with code 1.

- **Anchor hash:** the hash the slice continues from. An export that starts at the first event anchors to the genesis hash (all zeros).
- **Chaining exports:** keep the last hash of each export. Pass it as `--anchor <hash>` when verifying the next export of a later range, to prove nothing was removed in between.
- **Range report:** `GET /api/audit/report?from=&to=` gives counts by event type, the first and last event id, and both checks (the range on its own, and the whole chain). File it with the export.

CSV cells that a spreadsheet would read as a formula (starting with `=`, `+`, `-` or `@`) are prefixed with an apostrophe, so opening an export can never run anything.
