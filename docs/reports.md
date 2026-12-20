# Reports

Ready-made reports over the graph as it stands now. Every report is available as CSV (`?format=csv`, the default) for spreadsheets, or as JSON (`?format=json`).

| Report | Endpoint | One row per |
| --- | --- | --- |
| Effective access | `GET /api/reports/access` | privilege a person holds on a resource, directly or through nested groups. `held_by` names the grant holder, and `via_groups` the group path |
| Devices | `GET /api/reports/devices` | device, with status, site, model and assigned operator |
| Models in use | `GET /api/reports/models` | model release, with active and total device counts |

`GET /api/reports` lists the reports and their columns. In the web app, the **Reports** page previews the first 50 rows and downloads the full CSV.

Every signed-in role can run reports. For an access review, pair the access report with the open `leaver-holds-access` findings (see `docs/policies.md`).
