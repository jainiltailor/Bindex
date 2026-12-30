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

These are **observed** events: Bindex saw the difference between two syncs, so `occurred_at` is the sync time. Events read from a source's own activity log (sign-ins, for example) go to a separate **native** channel, with `occurred_at` taken from the source. See the `activity` section in [mapping.md](mapping.md).

## Tamper evidence

Every event stores the hash of the previous event and its own hash:

```text
hash = SHA-256( previous_hash || occurred_at || observed_at || channel || event_type || subject || before || after || source || actor )
```

Each field is written as its UTF-8 byte length, a colon and the value, and a missing value as `~`. The length prefixes make the encoding unambiguous: no value, even one containing newlines or separators, can shift a field boundary and produce the same bytes as different content. JSON is hashed in a fixed form (keys sorted, no whitespace) and times at microsecond precision, so values read back from PostgreSQL hash identically. Appends take a database lock, so two writers can never fork the chain.

`AuditLog.VerifyAsync` recomputes the chain and reports the first event that doesn't match, with a `problem` code:

| `problem` | Meaning |
| --- | --- |
| `hash_mismatch` | An event's content was edited |
| `link_mismatch` | An event was removed or inserted; reported on the event after the gap |
| `checkpoint_overlap` | Events remain below the latest retention checkpoint |
| `head_missing` | The expected head no longer exists: the newest events were removed |
| `head_mismatch` | The expected head exists with a different hash: history was rewritten |

### Anchoring the head

A hash chain on its own cannot show that its **newest** events were deleted, or that someone with database access rebuilt the whole chain: what is left is still internally consistent. So every check also returns the chain's `head` (newest event id and hash). Record it somewhere Bindex cannot change, such as a ticket, an email to the auditor or a write-once bucket. Later, pass it back:

```text
GET /api/audit/verify?expectedHeadId=4211&expectedHeadHash=9303a8c3...
```

The check then also fails if that event is gone (`head_missing`) or has a different hash (`head_mismatch`). A head older than the latest retention checkpoint is accepted, because those events were archived on purpose.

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

## Retention and archiving

By default every audit event is kept. To keep only recent events in the database, set:

```json
"Bindex": {
  "AuditRetention": {
    "RetentionDays": 365,
    "ArchiveDirectory": "/var/lib/bindex/audit-archive"
  }
}
```

The worker then runs retention once a day. An Admin can also run it at any time with `POST /api/audit/retention/run`.

Each run removes old events without breaking the chain:

1. Takes the chain lock, so nothing can be appended meanwhile.
2. Writes every event observed before the cut-off to one gzip-compressed NDJSON file (`audit-<first id>-<last id>.ndjson.gz`), in the same format as `/api/audit/export?format=ndjson`.
3. Checks that the archived events chain correctly from the previous checkpoint, or from the genesis hash on the first run. If they don't, the file is removed and nothing is deleted.
4. Records a checkpoint holding the archived id range, the hash of the last archived event, and the archive file's SHA-256.
5. Deletes the archived events in batches.

The newest event is always kept, so new events keep chaining from it.

`GET /api/audit/verify` starts from the latest checkpoint's hash and reports it as `anchorEventId`. It also fails if any event at or below the checkpoint is still present. `GET /api/audit/checkpoints` lists every checkpoint, so an auditor can match each archive file to its SHA-256 and hash range. `AuditRetention.VerifyArchiveAsync` checks an archive file on its own: file hash, internal chain, and both ends.

Keep the archive directory on durable storage with its own backup. The database only keeps the checkpoints.
