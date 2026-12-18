#!/usr/bin/env bash
# Nightly reporting export for Tableau.
#
# Flattens the operational data into curated, PII-free tables and writes them to S3 as gzip
# JSON Lines, partitioned by snapshot date. Glue tables with partition projection and an Athena
# workgroup (infra/terraform/reporting.tf) sit on top; Tableau connects through its native
# Amazon Athena connector. Reporter contact details and staff usernames never leave the host.
set -euo pipefail

#
# Local mode (no AWS): writes the same files to a folder that Tableau's JSON connector can open.
#   PARKOPS_DB=src/ParkOps.Api/parkops.dev.db REPORTING_OUT_DIR=./reporting-out deploy/export-reporting.sh
APP_DIR=/opt/parkops
DB="${PARKOPS_DB:-$APP_DIR/data/parkops.db}"
OUT_DIR="${REPORTING_OUT_DIR:-}"
BUCKET=""
[[ -n "$OUT_DIR" ]] || BUCKET="$(cat "$APP_DIR/reporting-bucket")"
DT="${1:-$(date -u +%Y-%m-%d)}"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

[[ -f "$DB" ]] || { echo "no database yet; skipping"; exit 0; }

# Consistent point-in-time copy so the export never blocks the live API.
sqlite3 "$DB" ".backup '$TMP/snap.db'"

ts() { echo "strftime('%Y-%m-%d %H:%M:%S', $1)"; }

sqlite3 -batch -noheader "$TMP/snap.db" > "$TMP/service_requests.json" <<SQL
.mode list
SELECT json_object(
  'tracking_code',    r.TrackingCode,
  'category',         r.Category,
  'status',           r.Status,
  'is_open',          json(CASE WHEN r.Status IN ('Submitted','Triaged','Assigned','InProgress') THEN 'true' ELSE 'false' END),
  'is_safety_hazard', json(CASE WHEN r.IsSafetyHazard THEN 'true' ELSE 'false' END),
  'priority_score',   r.PriorityScore,
  'report_count',     r.ReportCount,
  'latitude',         r.Latitude,
  'longitude',        r.Longitude,
  'park_name',        p.Name,
  'district',         p.District,
  'crew_name',        c.Name,
  'created_at_utc',   $(ts r.CreatedAtUtc),
  'sla_due_at_utc',   $(ts r.SlaDueAtUtc),
  'resolved_at_utc',  $(ts r.ResolvedAtUtc),
  'sla_breached',     json(CASE WHEN r.SlaBreached THEN 'true' ELSE 'false' END),
  'hours_to_resolve', CASE WHEN r.ResolvedAtUtc IS NOT NULL
                           THEN ROUND((julianday(r.ResolvedAtUtc) - julianday(r.CreatedAtUtc)) * 24, 2) END,
  'met_sla',          CASE WHEN r.ResolvedAtUtc IS NULL THEN NULL
                           WHEN r.ResolvedAtUtc <= r.SlaDueAtUtc THEN json('true') ELSE json('false') END
)
FROM ServiceRequests r
LEFT JOIN Parks p ON p.Id = r.ParkId
LEFT JOIN Crews c ON c.Id = r.AssignedCrewId
WHERE r.DuplicateOfId IS NULL;
SQL

sqlite3 -batch -noheader "$TMP/snap.db" > "$TMP/request_events.json" <<SQL
.mode list
SELECT json_object(
  'tracking_code', r.TrackingCode,
  'event_type',    e.Type,
  'from_status',   e.FromStatus,
  'to_status',     e.ToStatus,
  'actor_role',    CASE WHEN e.Actor IN ('resident','system') THEN e.Actor ELSE 'staff' END,
  'at_utc',        $(ts e.AtUtc)
)
FROM RequestEvents e JOIN ServiceRequests r ON r.Id = e.ServiceRequestId;
SQL

for t in service_requests request_events; do
  rows=$(wc -l < "$TMP/$t.json" | tr -d ' ')
  if [[ -n "$OUT_DIR" ]]; then
    mkdir -p "$OUT_DIR"
    cp "$TMP/$t.json" "$OUT_DIR/$t.json"
    echo "exported $rows rows to $OUT_DIR/$t.json"
    continue
  fi
  gzip -9 "$TMP/$t.json"
  aws s3 cp --only-show-errors --sse AES256 "$TMP/$t.json.gz" "s3://$BUCKET/$t/dt=$DT/$t.json.gz"
  echo "exported $rows rows to s3://$BUCKET/$t/dt=$DT/"
done
