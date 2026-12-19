-- Curated Athena views for Tableau. Run once per environment in the reporting workgroup
-- (database: <project>_<env>_reporting). Tableau connects to these views, not raw tables,
-- so dashboards always show the latest daily snapshot without date filters.

-- Latest snapshot of every request.
CREATE OR REPLACE VIEW service_requests_current AS
SELECT *
FROM service_requests
WHERE dt = (SELECT max(dt) FROM service_requests WHERE dt >= current_date - INTERVAL '7' DAY);

-- Daily backlog trend from the snapshot history (each partition is one day's state).
CREATE OR REPLACE VIEW backlog_daily AS
SELECT
  dt                                                        AS snapshot_date,
  park_name,
  district,
  category,
  count_if(is_open)                                         AS open_requests,
  count_if(is_open AND is_safety_hazard)                    AS open_hazards,
  count_if(is_open AND sla_breached)                        AS open_breached,
  avg(CASE WHEN is_open THEN priority_score END)            AS avg_open_priority
FROM service_requests
GROUP BY 1, 2, 3, 4;

-- Resolution performance, one row per resolved request (latest snapshot).
CREATE OR REPLACE VIEW resolutions AS
SELECT
  tracking_code, category, park_name, district, crew_name, is_safety_hazard,
  created_at_utc, resolved_at_utc, sla_due_at_utc, hours_to_resolve, met_sla,
  date_trunc('week', resolved_at_utc) AS resolved_week
FROM service_requests_current
WHERE resolved_at_utc IS NOT NULL;

-- Stage cycle times: how long requests sit in each status before moving on.
CREATE OR REPLACE VIEW stage_durations AS
WITH ordered AS (
  SELECT
    tracking_code, to_status, at_utc,
    lead(at_utc) OVER (PARTITION BY tracking_code ORDER BY at_utc) AS next_at
  FROM request_events
  WHERE dt = (SELECT max(dt) FROM request_events WHERE dt >= current_date - INTERVAL '7' DAY)
    AND to_status IS NOT NULL
)
SELECT tracking_code, to_status AS stage, at_utc AS entered_at, next_at AS left_at,
       date_diff('minute', at_utc, next_at) / 60.0 AS hours_in_stage
FROM ordered
WHERE next_at IS NOT NULL;

-- Asset reliability: failures per asset over the last year, for repair-vs-replace decisions.
-- A failure is a resident report (not preventive work) that wasn't rejected.
CREATE OR REPLACE VIEW asset_failures AS
SELECT
  asset_tag,
  asset_kind,
  park_name,
  district,
  count(*)                                                                  AS failures_365d,
  count_if(created_at_utc >= current_timestamp - INTERVAL '180' DAY)        AS failures_180d,
  count_if(is_open)                                                         AS open_now,
  max(created_at_utc)                                                       AS last_failure_at,
  date_diff('day', min(created_at_utc), max(created_at_utc)) * 1.0
    / nullif(count(*) - 1, 0)                                               AS mean_days_between_failures,
  avg(hours_to_resolve)                                                     AS avg_hours_to_resolve,
  count_if(created_at_utc >= current_timestamp - INTERVAL '180' DAY) >= 3   AS replacement_candidate
FROM service_requests_current
WHERE asset_tag IS NOT NULL
  AND source = 'Resident'
  AND status <> 'Rejected'
  AND created_at_utc >= current_timestamp - INTERVAL '365' DAY
GROUP BY 1, 2, 3, 4;
