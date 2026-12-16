# Identity and link resolution

After each source is mapped, Bindex works out which records describe the same real-world thing, then connects relationships and grants to those things. Two rules run through all of it: **nothing is merged on similarity**, and **anything uncertain goes to review instead of being guessed**.

## Identities

Records are the same entity only when they have the same type and the same canonical key (for example the same normalised MAC address). The mapping produces those keys, so "same" is exact and explainable.

When several records describe one entity, a **survivorship policy** decides which values win:

1. Sources in the configured priority order (for example HR before camera ops).
2. Within one source, rows with a preferred status first (by default `active`), so a live registration beats an old duplicate.
3. Then the order the rows were read.

The most trusted record becomes the entity's primary origin. Other records fill in any attribute it leaves empty. Every record stays attached as an origin, so each value can be traced back to the row it came from.

## Match keys and conflicts

Match keys are the other identifiers an entity is known by (a device's serial, a person's login). Other sources use them to refer to the entity when they don't hold the canonical key.

If two different entities claim the same match key value, for example two physical cameras registered with the same serial, that value is reported as a **conflict** and cannot be used to identify either of them.

## Links

Each relationship or grant endpoint is resolved in one of three ways:

| Endpoint | Outcome |
| --- | --- |
| Canonical key of an entity that exists | Resolved |
| Match key that exactly one entity holds | Resolved, with confidence 0.95 instead of 1.0 |
| Match key held by several entities | **Ambiguous**: sent to review with the candidates listed |
| Key or match value nobody holds | **Unresolved**: sent to review |

The same link found in several rows is stored once, with every row kept as evidence. Relationships are recorded as *implied* (they come from columns in the same row) and grants as *explicit* (they come from a table of grants).

## Measured on the demo estate

| Measure | Result |
| --- | --- |
| Users, devices, models, groups, sites | 200, 503, 6, 9, 5 |
| Re-registered cameras merged into their live device | 4 of 4 |
| Serial typos reported as conflicts | 3 of 3 |
| Links and grants compared with the ground truth | Identical sets: no missing links, no extra links |
| Items sent to review | 0 |
