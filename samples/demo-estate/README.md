# Demo estate

A synthetic, deliberately messy set of source systems used for development, testing and demos. No real organisation's data is ever used.

## Planned sources

| Source | Engine | Contents |
| --- | --- | --- |
| Camera operations | SQL Server | 500 vision cameras across 4 sites, 6 detection models, deployment history |
| HR export | CSV | 200 users with departments, managers and status |
| Access control | PostgreSQL | Groups, roles and grants, including nested groups |

## Deliberate problems

- No binding tables between the three systems
- Mixed MAC address formats and email letter case
- A few conflicting serial numbers
- Rows deleted between syncs

## Ground truth

`ground_truth.csv` will list every true link, so matching accuracy and inferred-link precision can be measured on every change.
