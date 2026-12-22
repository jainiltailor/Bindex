# Questions to expect

**Why not Cartography?**
Cartography is a good open-source asset graph, with a connector written per product (AWS, Okta, Entra ID and so on) that loads into Neo4j. Bindex is for the data that has no ready-made connector: your own SQL Server, PostgreSQL and CSV systems with their own schemas. It maps them with a mapping file instead of code, and it explains every inferred link. The two can work together, since Bindex can also read APIs.

**Why not our CMDB?**
A CMDB holds what someone entered into it. Bindex reads the systems that actually run the estate, reconciles them, and shows where they disagree (conflicts, stale access, unassigned devices). It can feed a CMDB rather than replace it.

**Does our data leave our network?**
No. Bindex is self-hosted: Docker Compose on one server, or Kubernetes with the Helm chart. Nothing calls out except webhooks you configure.

**What load does it put on our databases?**
Read-only, logged SELECT statements, paged by primary key, with timeouts and read-only sessions. The exact queries are documented so your DBA can approve them. Syncs run on a schedule you choose.

**How do we know the inferred links are right?**
Links are only made on strong keys. Every link carries its derivation, a confidence score and its source rows. Ambiguous matches go to a review queue, never into the graph. On the demo estate, the resolved links match the ground truth exactly: none missing, none extra.

**Can someone change history?**
Every change is a hash-chained audit event. Editing or deleting any stored event breaks the chain, and verification shows where. Archived events are checked before they are removed, and the archive files can be verified on their own.

**How big can it get?**
Throughput is linear: about 10,500 entities and relationships per second on a first load, and 33,000 per second on a re-sync. 250,000 camera rows load in about 1.5 minutes. See `docs/performance.md`.

**What does it cost?**
Self-hosted, licensed per managed entity, with a support tier. (Confirm the model before pitching; see the action plan.)

**How do you know who actually uses a device?**
From activity logs, such as console sign-ins. Each sign-in is kept as an audit event. A person active on the same device on 5 or more days in 30 gets an inferred `USES` link, marked as inferred, with the sign-ins behind it as evidence. It never replaces the assignment: it shows where real use and the records disagree.

**What's next?**
More ready-made API connectors (Entra ID, Intune, Okta) on top of the generic REST connector, more activity sources, and more policy rules.
