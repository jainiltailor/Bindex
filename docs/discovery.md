# Finding hidden links

Many estates link records without declaring it. A camera table stores an `owner_badge` that matches badge numbers in the HR
export, but no foreign key or binding table says so. Bindex can find such references by comparing column values.

## How it works

For every enabled source, Bindex reads up to 10,000 rows per object and collects the distinct values of each column, trimmed and
upper-cased. Then, for each pair of columns in different objects:

1. The referenced column must be a candidate key: every non-empty value appears once.
2. The dependent column must have at least 5 distinct values, each at least 3 characters long. Short values such as `Y`/`N`
   overlap by chance.
3. When both columns hold only whole numbers, their names must agree (for example `person_id` and `id` in `people`). Small
   integers overlap almost everywhere, so value overlap alone proves nothing.
4. The share of the dependent column's distinct values found in the referenced column (containment) must reach the threshold,
   0.8 by default.

Each suggestion reports the containment, the counts and up to five values that were not found. Those examples are often the
most useful part: they point at typos, retired records or rows from another system.

## What to do with a suggestion

Suggestions are never applied automatically. If a suggestion is right, add a relationship to the dependent object's mapping
(see [mapping.md](mapping.md)) and the next sync creates the links, with the usual review items for values that do not resolve.

## Limits

- The scan is a sample: objects larger than 10,000 rows are only partly read.
- It compares exact normalised values. References that need a transform (a prefix, a different MAC format) are not found;
  map them with an expression instead.
- A scan reads every enabled source, so run it when the sources can take the load.
