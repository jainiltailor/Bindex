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

When `WebhookUrl` is set, each evaluation that opens new findings POSTs one JSON message:

```json
{
  "product": "Bindex",
  "at": "2026-01-06T09:00:00+00:00",
  "newFindings": [
    { "id": "…", "ruleId": "leaver-holds-access", "subjectId": "…", "severity": "high", "message": "…", "firstSeenAt": "…" }
  ],
  "stillOpen": 12,
  "resolved": 1
}
```

A finding is announced once, when it opens. Delivery has a 10-second timeout. A failure is logged, never fails the sync, and the findings stay open in Bindex. Teams, Slack and most chat tools accept this through an incoming-webhook bridge.

## API and web app

| Endpoint | Purpose |
| --- | --- |
| `GET /api/policy/findings?status=open\|resolved\|all&rule=` | Findings, highest severity first, with the subject entity |
| `GET /api/policy/summary` | Open findings per rule and severity |
| `POST /api/policy/evaluate` | Evaluate now (Mapper or Admin) |

The web app's **Findings** page lists them, filters by rule, links to each subject, can evaluate on demand, and downloads every open finding as CSV (the `findings` report in `docs/reports.md`).
