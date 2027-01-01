# Changelog

All notable changes to Bindex. Each line is one merged milestone.

## 1.0.0 (2026-12-21)

First complete release: every item in the build plan is in place.

### Foundations
- Solution scaffold: .NET 10 API, background worker, React web app, Docker Compose stack and CI.
- Synthetic, deliberately messy demo estate (SQL Server, PostgreSQL, CSV) with a ground-truth answer key.
- Canonical store on PostgreSQL: a temporal graph of entities, links and grants, with provenance and as-of queries.

### Connectors
- Read-only SQL Server connector with catalog discovery and keyset-paged extraction.
- Read-only PostgreSQL and CSV connectors, plus column profiling that spots keys, emails and MAC addresses.
- Generic REST / JSON API connector.
- Microsoft Entra ID preset on the REST connector: users, groups, members, app role assignments and sign-ins, with paging and client-credentials sign-in.

### Mapping and resolution
- YAML mapping files with validation and a sandboxed expression language for normalisation.
- Identity resolution on exact strong keys, with conflicts sent to review instead of guessed.
- Link resolution with derivation, confidence and evidence for every link.
- Review queue, plus discovery of hidden links between tables with no declared foreign key.
- Effective access through nested groups, with the group chain shown.
- Activity events from source logs (such as sign-ins), with inferred `USES` links from repeated use.
- Mapping suggestions from column profiles: entity type, keys and attributes, each with a confidence and reasons.
- Guided mapping wizard: pick a table, choose an entity type, map columns from suggestions, preview rows, save as YAML.
- Edge cases fixed: collision-free row keys, hashed long keys, and blank values no longer replace real ones on merge.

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
- Single sign-on with OIDC (Entra ID, Keycloak), with roles mapped from a claim or group.
- Accessibility: keyboard navigation, screen reader labels, focus rings, a text alternative for the graph, contrast fixes, reduced motion and small-screen layout.

### Operations and security
- Security hardening: security headers, sign-in rate limiting, request size limits, cross-site protection.
- Load test harness and bulk COPY for large first loads.
- Helm chart, container image publishing and install guide.
- End-to-end smoke test, run in CI against the built images.
- CI checks for known vulnerable NuGet and npm packages; Dependabot updates.
- Graph benchmark at about 1M entities and 10M relationships; bounded hops at hubs and trigram search indexes.
- Backup and restore scripts, and a CI upgrade test from the previous release that checks data and the audit chain survive.
- Diagnostics bundle for support, with secrets redacted.
- Release workflow: a version tag builds and publishes the images and creates the GitHub release from this changelog.

### Pitch
- Five-minute demo script, numbers to quote and FAQ.
