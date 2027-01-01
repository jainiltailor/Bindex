-- Builds a synthetic graph for tools/Bindex.LoadTest --graph-bench (see docs/performance.md).
-- Run with: psql -d <migrated scratch database> -f tools/Bindex.LoadTest/graph-bench.sql
\set ON_ERROR_STOP on
\timing on
-- sizes
\set users 300000
\set devices 650000
\set apps 1000
\set groups 5000
\set sites 2000
CREATE TEMP TABLE first_names(i int, n text); INSERT INTO first_names SELECT row_number() over () - 1, n FROM unnest(ARRAY['Aarav','Amelia','Arjun','Ava','Ben','Chloe','Daniel','Diya','Ella','Ethan','Fatima','Finn','Grace','Hannah','Harry','Isla','Jack','James','Kavya','Leo']) n;
CREATE TEMP TABLE last_names(i int, n text); INSERT INTO last_names SELECT row_number() over () - 1, n FROM unnest(ARRAY['Smith','Jones','Patel','Taylor','Brown','Williams','Wilson','Johnson','Davies','Shah','Evans','Thomas','Roberts','Khan','Walker','Wright','Robinson','Thompson','White','Hughes']) n;

-- entity id for (type, n): md5-derived, deterministic
CREATE OR REPLACE FUNCTION bench_id(t int, n bigint) RETURNS uuid LANGUAGE sql IMMUTABLE AS $$ SELECT md5(t || ':' || n)::uuid $$;

INSERT INTO entities (id, type, canonical_key, first_seen, last_seen, missed_syncs)
SELECT bench_id(1, i), 1, 'user' || i || '@bench.example', now(), now(), 0 FROM generate_series(0, :users - 1) i
UNION ALL SELECT bench_id(2, i), 2, lpad(to_hex(i), 12, '0'), now(), now(), 0 FROM generate_series(0, :devices - 1) i
UNION ALL SELECT bench_id(3, i), 3, 'app-' || i || '@1.0', now(), now(), 0 FROM generate_series(0, :apps - 1) i
UNION ALL SELECT bench_id(4, i), 4, 'Group ' || i, now(), now(), 0 FROM generate_series(0, :groups - 1) i
UNION ALL SELECT bench_id(5, i), 5, 'site:S' || i, now(), now(), 0 FROM generate_series(0, :sites - 1) i;

INSERT INTO entity_versions (entity_id, display_name, status, attributes, valid_from)
SELECT bench_id(1, g.n), f.n || ' ' || l.n || ' ' || g.n, 'Active', '{}'::jsonb, now() FROM generate_series(0, :users - 1) AS g(n)
  JOIN first_names f ON f.i = g.n % 20 JOIN last_names l ON l.i = (g.n / 20) % 20
UNION ALL SELECT bench_id(2, i), 'CAM-' || lpad(i::text, 7, '0'), 'active', '{}'::jsonb, now() FROM generate_series(0, :devices - 1) i
UNION ALL SELECT bench_id(3, i), 'detector-' || i, null, '{}'::jsonb, now() FROM generate_series(0, :apps - 1) i
UNION ALL SELECT bench_id(4, i), 'Group ' || i, null, '{}'::jsonb, now() FROM generate_series(0, :groups - 1) i
UNION ALL SELECT bench_id(5, i), 'Site S' || i, null, '{}'::jsonb, now() FROM generate_series(0, :sites - 1) i;

-- device -> app, site, user (1.95M)
INSERT INTO edges (id, type, from_entity_id, to_entity_id, properties, derivation, confidence, valid_from)
SELECT gen_random_uuid(), 'RUNS', bench_id(2, i), bench_id(3, i % :apps), '{}'::jsonb, 1, 1, now() FROM generate_series(0, :devices - 1) i
UNION ALL SELECT gen_random_uuid(), 'LOCATED_AT', bench_id(2, i), bench_id(5, i % :sites), '{}'::jsonb, 1, 1, now() FROM generate_series(0, :devices - 1) i
UNION ALL SELECT gen_random_uuid(), 'ASSIGNED_TO', bench_id(2, i), bench_id(1, i % :users), '{}'::jsonb, 2, 0.95, now() FROM generate_series(0, :devices - 1) i;

-- user -> 10 groups (3M)
INSERT INTO edges (id, type, from_entity_id, to_entity_id, properties, derivation, confidence, valid_from)
SELECT gen_random_uuid(), 'MEMBER_OF', bench_id(1, u), bench_id(4, (u * 7 + j * 131) % :groups), '{}'::jsonb, 1, 1, now()
FROM generate_series(0, :users - 1) u, generate_series(0, 9) j;

-- user -> 17 devices used (5.1M)
INSERT INTO edges (id, type, from_entity_id, to_entity_id, properties, derivation, confidence, valid_from)
SELECT gen_random_uuid(), 'USES', bench_id(1, u), bench_id(2, (u * 2 + j * 37) % :devices), '{}'::jsonb, 3, 0.8, now()
FROM generate_series(0, :users - 1) u, generate_series(0, 16) j;

-- one very large hub: a site that 300,000 devices are also located at
INSERT INTO entities (id, type, canonical_key, first_seen, last_seen, missed_syncs) VALUES (bench_id(5, 999999), 5, 'site:MEGA', now(), now(), 0);
INSERT INTO entity_versions (entity_id, display_name, status, attributes, valid_from) VALUES (bench_id(5, 999999), 'Site MEGA', null, '{}', now());
INSERT INTO edges (id, type, from_entity_id, to_entity_id, properties, derivation, confidence, valid_from)
SELECT gen_random_uuid(), 'LOCATED_AT', bench_id(2, i), bench_id(5, 999999), '{}'::jsonb, 1, 1, now() FROM generate_series(0, 299999) i;

ANALYZE entities; ANALYZE entity_versions; ANALYZE edges;
SELECT count(*) AS entities FROM entities;
SELECT count(*) AS edges FROM edges;
SELECT pg_size_pretty(pg_database_size(current_database())) AS size;
