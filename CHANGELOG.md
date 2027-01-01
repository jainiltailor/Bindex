# Changelog

All notable changes to Bindex. Each line is one merged milestone.

## 0.1.0 (unreleased)

### Foundations
- Solution scaffold: .NET 10 API, background worker, React web app, Docker Compose stack and CI.
- Synthetic, deliberately messy demo estate (SQL Server, PostgreSQL, CSV) with a ground-truth answer key.
- Canonical store on PostgreSQL: a temporal graph of entities, links and grants, with provenance and as-of queries.

### Connectors
- Read-only SQL Server connector with catalog discovery and keyset-paged extraction.
- Read-only PostgreSQL and CSV connectors, plus column profiling that spots keys, emails and MAC addresses.
- Generic REST / JSON API connector.

### Mapping and resolution
- YAML mapping files with validation and a sandboxed expression language for normalisation.
- Identity resolution on exact strong keys, with conflicts sent to review instead of guessed.
- Link resolution with derivation, confidence and evidence for every link.
- Review queue, plus discovery of hidden links between tables with no declared foreign key.
- Effective access through nested groups, with the group chain shown.
- Activity events from source logs (such as sign-ins), with inferred `USES` links from repeated use.

### Sync and audit
- Sync applier that records every change as a hash-chained, append-only audit event.
- Scheduled syncs with schema drift protection.
- Audit export (CSV, JSON) with offline chain verification.
- Audit retention that archives verified events before removing them.
- Provenance: "why is this here?" for every entity, link and grant.
- Audit chain hardening: length-prefixed hash encoding, problem codes, and head anchoring that detects removed or rewritten history.

### Policies and reports
- Policy rules with findings and webhook alerts: leavers holding access, leavers still active after their leave date, unassigned devices, unapproved models.
- Reports as CSV or JSON: effective access, devices, models in use, open findings, device usage.
- Overview dashboard.
- Email alerts through any SMTP server, per-rule channel choice, and a test button for each channel.

### Web app and API
- REST API with OpenAPI, demo loader, and source management.
- Web app: search, entity view with graph, timeline, activity and provenance, plus Sources, Review, Findings, Reports and Audit pages.
- Local accounts with Admin, Mapper, Auditor and Viewer roles.

### Operations and security
- Security hardening: security headers, sign-in rate limiting, request size limits, cross-site protection.
- Load test harness and bulk COPY for large first loads.
- Helm chart, container image publishing and install guide.
- End-to-end smoke test, run in CI against the built images.
- CI checks for known vulnerable NuGet and npm packages; Dependabot updates.
- Graph benchmark at about 1M entities and 10M relationships; bounded hops at hubs and trigram search indexes.

### Pitch
- Five-minute demo script, numbers to quote and FAQ.
