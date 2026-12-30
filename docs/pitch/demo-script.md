# Five-minute demo script

Uses the built-in demo estate: three messy systems with no shared keys and no binding tables. Start with `docker compose up --build` (the demo loader is on by default; `BINDEX_DEMO_ENABLED=false` turns it off) and open the web app.

| Time | Do | Say |
| --- | --- | --- |
| 0:00 | Show the empty home page | "This company has three systems: camera operations in SQL Server, an HR export in CSV, and access control in PostgreSQL. They share no keys. Nobody can answer who can change what on which camera." |
| 0:30 | **Load demo: day 1** | "Bindex reads them read-only, maps them onto one model, and matches records across systems on strong keys: email, login, MAC, serial." |
| 1:00 | Point at the tiles | "200 people, 503 cameras, 6 models, 9 groups, 5 sites, and every relationship between them. Four cameras registered twice were merged. Three serial-number clashes went to review instead of being guessed." |
| 1:20 | Search `NTG-01-CAM-002` and open it | "Here is one camera: its model, its site, its operator, all from different systems." |
| 1:40 | Open **Why is this here?** and expand a link | "Every link explains itself: how it was found, how confident Bindex is, and the exact source rows behind it." |
| 2:00 | Search `LDN-02-CAM-002`, open it, scroll to **Recent activity** | "The camera console logs every sign-in. Olivia Shah is the assigned operator, but Priya Brown signs in almost every day. Bindex inferred that she uses this camera. No system records that, and five cameras in this estate are like it." |
| 2:30 | Open a member of **Camera Admins**, then **Effective access** | "This person can administer every site through Camera Admins, which sits inside Security Team. No one table says that." |
| 3:00 | **Findings**, filter to `leaver-still-active` | "Policies run after every sync. Ethan Wood, Jack Davies and Oscar White have left, according to HR, but they still sign in to cameras. Fourteen more findings show leavers who still hold access. Findings can go to Teams or Slack by webhook." |
| 3:30 | Home, then **Apply day 2 changes** | "Next day: 25 cameras get a model upgrade, 5 are removed, 3 people leave, 2 join." |
| 4:00 | Open the audit log and timeline, and set **As of** to yesterday | "Every change is in a hash-chained audit log. I can see the estate exactly as it was yesterday." |
| 4:30 | **Findings** again, then **Reports**: download **Effective access**, then preview **Device usage** | "Three new leaver findings appeared on their own. The access review your auditors ask for is one download, and this one lists every camera where the person using it is not the person assigned to it." |
| 5:00 | Close | "Self-hosted, read-only, works on the databases you already have, and it never shows a link it can't explain." |

## Numbers to quote

All from the demo estate, checked on a fresh install:

| What | Day 1 | After day 2 |
| --- | --- | --- |
| People | 200 | 202 |
| Cameras (devices) | 503 | 498 |
| Console sign-ins | 825 | 825 |
| Inferred `USES` links | 82 | 81 (one camera removed) |
| `USES` links where nobody is assigned | 5 | 5 |
| Open `leaver-holds-access` findings | 14 | 17 |
| Open `leaver-still-active` findings | 3 | 3 |

Check them again on the machine you present from with `bash scripts/smoke-test.sh`. It confirms the day 2 counts and that the audit chain verifies.

## Before you present

- Run the whole script once on the machine you will present from, and keep a recorded backup video.
- Reset between runs: `docker compose down -v && docker compose up -d`.
- Keep `docs/pitch/faq.md` open for questions.
- Run `bash scripts/smoke-test.sh` after starting the stack, so you know every step works before you go on stage.
