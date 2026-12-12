-- Preflight checks for the legacy statistics migration (docs/legacy-statistics-migration-plan.md §5).
-- Run read-only against the VeloTimer v1 database (the Users.Migration "velotimerdb" connection), for example:
--   psql "$VELOTIMERDB" -f agent/src/Agent.Legacy/preflight.sql
\set ON_ERROR_STOP on
SET default_transaction_read_only = on;
SET TIME ZONE 'UTC';

\echo '1. Passings in total, with the first and last time'
SELECT count(*) AS passings, min(time) AS first_utc, max(time) AS last_utc FROM velotimer.passing;

\echo '2. Passings per year'
SELECT extract(year FROM time)::int AS year, count(*) AS passings
  FROM velotimer.passing GROUP BY 1 ORDER BY 1;

\echo '3. Passings and transponders per timing system (the agent rejects anything but Mylaps_X2)'
SELECT tr.timing_system, count(DISTINCT tr.id) AS transponders, count(p.id) AS passings
  FROM velotimer.transponder tr LEFT JOIN velotimer.passing p ON p.transponder_id = tr.id
 GROUP BY 1 ORDER BY 1;

\echo '4. Transponder IDs that are not a plain number (Timing rejects them as ProChips)'
SELECT tr.system_id, tr.timing_system, count(p.id) AS passings
  FROM velotimer.transponder tr LEFT JOIN velotimer.passing p ON p.transponder_id = tr.id
 WHERE tr.system_id !~ '^[0-9]+$'
 GROUP BY 1, 2 ORDER BY 3 DESC;

\echo '5. Tracks and loops that have passings (expect only sola-arena, loops 0 to 4)'
SELECT t.slug, l.loop_id, l.description, l.distance, count(p.id) AS passings, min(p.time) AS first_utc, max(p.time) AS last_utc
  FROM velotimer.track t
  JOIN velotimer.timing_loop l ON l.track_id = t.id
  LEFT JOIN velotimer.passing p ON p.loop_id = l.id
 GROUP BY 1, 2, 3, 4 ORDER BY 1, 2;

\echo '6. Hour of day (UTC) before and after 2023-01-01: a one or two hour shift means pre-2023 times need correcting'
SELECT extract(hour FROM time)::int AS hour_utc,
       count(*) FILTER (WHERE time < '2023-01-01') AS before_2023,
       count(*) FILTER (WHERE time >= '2023-01-01') AS from_2023
  FROM velotimer.passing GROUP BY 1 ORDER BY 1;

\echo '7. Rows per month in the last 13 months (to size dev test replays)'
SELECT date_trunc('month', time) AS month_utc, count(*) AS passings
  FROM velotimer.passing WHERE time >= date_trunc('month', now()) - interval '12 months'
 GROUP BY 1 ORDER BY 1;
