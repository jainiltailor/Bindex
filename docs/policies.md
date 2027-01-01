# Policies and alerts

Bindex checks the graph against policy rules after every sync. Each match becomes a **finding**. A finding stays open while the rule still matches. It resolves itself once a later evaluation no longer finds it, for example when the leaver's access is finally removed.

## Built-in rules

| Rule id | Severity | Flags | Default |
| --- | --- | --- | --- |
| `leaver-holds-access` | high | People whose status means they have left (leaver, left, terminated, inactive) and who still hold direct grants or group memberships | on |
| `leaver-still-active` | high | People whose status means they have left and who have activity events (such as sign-ins) after their leave date. The leave date is read from the first of `leave_date`, `left_on`, `termination_date` or `end_date` that holds an ISO date; people without one are not checked | on |
| `unapproved-model` | high | Devices running an application whose `name@version` is not on the approved list | off until `ApprovedModels` is set |
| `unassigned-device` | low | Active devices with no `ASSIGNED_TO` relationship | on |

## Configuration

```json
"Bindex": {
  "Policies": {
    "ApprovedModels": [ "person-detection@3.3", "ppe-detection@1.1" ],
    "LeaverAccess": true,
    "LeaverActivity": true,
    "UnassignedDevices": true,
    "WebhookUrl": "https://hooks.example.com/bindex"
  }
}
```

Set the same section for both the API and the worker. The worker evaluates after scheduled syncs, and the API after demo syncs and on request.

## Alerts

A finding is announced once, when it opens, on every configured channel. Delivery failures are logged, never fail the sync, and the findings stay open in Bindex either way.

### Webhook

When `WebhookUrl` is set, each evaluation that opens new findings POSTs one JSON message:

```json
{
  "product": "Bindex",
  "at": "2026-01-06T09:00:00+00:00",
  "test": false,
  "newFindings": [
    { "id": "…", "ruleId": "leaver-holds-access", "subjectId": "…", "severity": "high", "message": "…", "firstSeenAt": "…" }
  ],
  "stillOpen": 12,
  "resolved": 1
}
```

Delivery has a 10-second timeout. Teams, Slack and most chat tools accept this through an incoming-webhook bridge.

### Email

Email alerts go through any SMTP server: Microsoft 365, Google Workspace, Amazon SES, or an internal relay.

```json
"Bindex": {
  "Policies": {
    "Email": {
      "Host": "smtp.office365.com",
      "Port": 587,
      "Security": "auto",
      "Username": "bindex@example.com",
      "Password": "set this from a secret",
      "From": "Bindex <bindex@example.com>",
      "To": [ "security@example.com", "it-ops@example.com" ],
      "MinimumSeverity": "high",
      "WebAppUrl": "https://bindex.example.com"
    }
  }
}
```

| Setting | Meaning |
| --- | --- |
| `Host` | SMTP server. Empty turns email off |
| `Port` | 587 by default; 465 for implicit TLS; 25 for many internal relays |
| `Security` | `auto` (default: implicit TLS on port 465, otherwise STARTTLS, which is then required), `starttls`, `tls`, or `none` for a relay on a trusted network only |
| `Username`, `Password` | Leave both empty for relays that need no sign-in. Pass the password as the environment variable `Bindex__Policies__Email__Password` from a secret store, not in a file |
| `From`, `To` | Sender, and one or more recipients |
| `MinimumSeverity` | `low` (default, everything), `medium`, `high` or `critical` |
| `WebAppUrl` | When set, each email links to the Findings page |
| `SubjectPrefix` | `[Bindex]` by default |

Each email lists up to 50 new findings, highest severity first, and counts the rest. The subject says how many findings are new and how many of them are high or critical. A send has a 20-second timeout.

With the Helm chart, set `alertEmail` in `values.yaml`. The password goes into a Secret, or name an existing Secret that holds it under `smtp-password`.

### Choosing channels per rule

By default every rule alerts on every configured channel. `Channels` narrows that by rule id:

```json
"Policies": {
  "Channels": {
    "unassigned-device": [ "webhook" ],
    "unapproved-model": [ ]
  }
}
```

Here unassigned devices go to the webhook only, unapproved models alert nowhere (they still show on the Findings page), and every other rule goes everywhere. The channel names are `webhook` and `email`.

### Testing a channel

Administrators can check each channel under **Accounts → Alerts**. It shows whether a channel is on and where it sends (webhook paths are hidden, because they often carry a token), lists any problems with the settings, and has a **Send test** button that sends a clearly marked test message and shows the server's error if delivery fails. The same is available as `GET /api/admin/alerts` and `POST /api/admin/alerts/{channel}/test`.

## API and web app

| Endpoint | Purpose |
| --- | --- |
| `GET /api/policy/findings?status=open\|resolved\|all&rule=` | Findings, highest severity first, with the subject entity |
| `GET /api/policy/summary` | Open findings per rule and severity |
| `POST /api/policy/evaluate` | Evaluate now (Mapper or Admin) |
| `GET /api/admin/alerts` | Alert channels, their targets and any setting problems (Admin) |
| `POST /api/admin/alerts/{channel}/test` | Send a test message on `webhook` or `email` (Admin) |

The web app's **Findings** page lists them, filters by rule, links to each subject, can evaluate on demand, and downloads every open finding as CSV (the `findings` report in `docs/reports.md`).
