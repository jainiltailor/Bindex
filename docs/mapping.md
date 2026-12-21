# Mapping files

A mapping file tells Bindex how one source's tables and columns become canonical **entities** (User, Device, Application, Group, Resource), **relationships** and **grants**. It is plain YAML, so it can be reviewed, versioned and copied between installs. The onboarding UI writes it for you; this page describes the format.

Worked examples for the demo estate are in [`samples/demo-estate/mappings`](../samples/demo-estate/mappings).

## Shape

```yaml
version: 1
source: camera_ops                 # the connected source this file maps

entities:
  - type: Device                   # User | Device | Application | Group | Resource
    from: cam.Cameras              # schema.table, or a CSV file's name
    key: norm_mac(MacAddr)         # canonical key: the entity's identity across every source
    match:                         # other identifiers, used to find this entity from other sources
      serial: upper(trim(CameraSerial))
    display_name: Name
    status: "IsActive ? 'active' : 'retired'"
    attributes:                    # any extra fields, kept as JSON
      site: SiteCode
    where: IsActive                # optional row filter

relationships:
  - type: ASSIGNED_TO              # UPPER_SNAKE_CASE
    from_object: cam.Cameras
    from: { type: Device, key: norm_mac(MacAddr) }
    to:   { type: User,   key: norm_email(OperatorEmail) }
    properties: { since: norm_date(AssignedOn) }

grants:
  - from_object: ac.grants
    where: principal_type == 'user'
    principal: { type: User, match: { login: norm_login(principal_ref) } }
    privilege: privilege
    resource:  { type: Device, match: { serial: upper(resource_ref) } }
```

An endpoint (`from`, `to`, `principal`, `resource`) names an entity either by its canonical `key` or by exactly one named `match` key. Match keys are how sources without a shared identifier are joined: the access control system knows people only by login, and the HR mapping declares `login` as a match key for users.

When a value is empty (no operator, no model), no relationship is produced for that row. When a key is empty, the row is reported as an issue rather than mapped.

## Validation

Loading a mapping runs three checks and reports every problem with its path (for example `entities[0].attributes.team`):

1. **Structure:** the JSON Schema in `src/Bindex.Core/Mapping/mapping.schema.json`.
2. **Expressions:** every expression must parse.
3. **References:** when the source has been discovered, every object and column must exist.

## Expressions

Expressions are small and sandboxed: they can read columns of the current row and call the functions below, nothing else. Column names are case-insensitive; use `[Column Name]` for names with spaces.

| Syntax | Meaning |
| --- | --- |
| `Column`, `[Odd Name]` | A column value (missing columns read as null) |
| `'text'`, `42`, `true`, `null` | Literals (`''` is a quote inside text) |
| `a + b` | Join as text (null if either is null) |
| `==` `!=` `<` `<=` `>` `>=` | Comparison (numbers numerically, otherwise exact text) |
| `&&` `\|\|` `!` | Logic |
| `a ?? b` | `a`, or `b` when `a` is null |
| `cond ? a : b` | Choose |

| Function | Result |
| --- | --- |
| `lower`, `upper`, `trim` | Case and spacing |
| `concat(a, b, ...)` | Joined text; null if any part is null |
| `coalesce(a, b, ...)` | First value that is not null or blank |
| `replace(text, find, with)`, `substring(text, start, length?)`, `split_part(text, sep, n)`, `digits(text)` | Text surgery (`start` is 0-based, `n` is 1-based) |
| `starts_with`, `ends_with`, `contains` | Case-insensitive tests |
| `is_null(v)`, `is_empty(v)`, `to_text(v)` | Checks and conversion |
| `norm_email(text)` | Trimmed, lower-case email; null if not an email |
| `norm_mac(text)` | 12 lower-case hex digits from any MAC format; null if not a MAC |
| `norm_login(text)` | Trimmed, upper-case `DOMAIN\user` |
| `norm_date(value)` | `yyyy-MM-dd`; null if not a date |

Limits: 2,000 characters and 32 levels of nesting per expression.

## Activity events

Rows that describe something that *happened* (sign-ins, check-outs, door
badges) can be mapped as activity rather than as entities:

```yaml
activity:
  - from_object: logins
    key: event_id               # unique per event in the source
    occurred_at: at             # when it happened (timestamp column)
    event_type: "'sign_in'"     # expression; stored as activity:<value>
    actor: { type: User, key: lower(user) }
    target: { type: Device, match: { hostname: lower(host) } }
    details: { ip: client_ip }  # optional extra fields
    where: success = true       # optional filter
```

Each event is written once to the audit log on the `native` channel, keeping
its original time. Re-syncing the same rows adds nothing. The entity page's
**Recent activity** card and `GET /api/entities/{id}/activity` show these events
for both the actor and the target; the change timeline leaves them out.

When an actor touches the same target on at least **5 distinct days within
30 days**, Bindex adds an inferred `USES` relationship (confidence 0.8,
derivation `inferred`, up to 20 events kept as evidence). It is skipped when a
mapped relationship between the same pair already exists, and it goes to the
review queue like other inferred links.
