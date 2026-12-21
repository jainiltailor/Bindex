# Five-minute demo script

Uses the built-in demo estate: three messy systems with no shared keys and no binding tables. Start with `docker compose up --build` (the demo loader is on by default; `BINDEX_DEMO_ENABLED=false` turns it off) and open the web app.

| Time | Do | Say |
| --- | --- | --- |
| 0:00 | Show the empty home page | "This company has three systems: camera operations in SQL Server, an HR export in CSV, and access control in PostgreSQL. They share no keys. Nobody can answer who can change what on which camera." |
| 0:30 | **Load demo: day 1** | "Bindex reads them read-only, maps them onto one model, and matches records across systems on strong keys: email, login, MAC, serial." |
| 1:00 | Point at the tiles | "200 people, 503 cameras, 6 models, 9 groups, 5 sites, and every relationship between them. Four cameras registered twice were merged. Three serial-number clashes went to review instead of being guessed." |
| 1:30 | Search `NTG-01-CAM-002` and open it | "Here is one camera: its model, its site, its operator, all from different systems." |
| 2:00 | Open **Why is this here?** and expand a link | "Every link explains itself: how it was found, how confident Bindex is, and the exact source rows behind it." |
| 2:30 | Open a member of **Camera Admins**, then **Effective access** | "This person can view every site through Camera Admins, which sits inside Security Team. No one table says that." |
| 3:00 | **Findings** | "Policies run after every sync. These are leavers HR has marked as gone who still hold access. They can go to Teams or Slack by webhook." |
| 3:30 | Home, then **Apply day 2 changes** | "Next day: 25 cameras get a model upgrade, 5 are removed, 3 people leave, 2 join." |
| 4:00 | Open the audit log and timeline, and set **As of** to yesterday | "Every change is in a hash-chained audit log. I can see the estate exactly as it was yesterday." |
| 4:30 | **Findings** again, then **Reports**, then download CSV | "Three new leaver findings appeared on their own. The access review your auditors ask for is one download." |
| 5:00 | Close | "Self-hosted, read-only, works on the databases you already have, and it never shows a link it can't explain." |

## Before you present

- Run the whole script once on the machine you will present from, and keep a recorded backup video.
- Reset between runs: `docker compose down -v && docker compose up -d`.
- Keep `docs/pitch/faq.md` open for questions.
