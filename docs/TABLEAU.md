# Tableau reporting

Parks leadership and city council want trends that the live staff console isn't built for:
backlog by district over months, SLA compliance by category, which crews close work fastest,
and where chronic problems cluster. ParkOps feeds Tableau from a curated reporting lake so
analysts never touch the operational database and never see resident contact details.

```
SQLite (EC2) ──nightly 02:45 UTC──► parkops-ops export (Go) ──► S3  reporting/<table>/dt=YYYY-MM-DD/*.json.gz
                                                              │
                                     Glue Data Catalog (partition projection, no crawlers)
                                                              │
                                     Athena workgroup (1 GiB/query cap, SSE results)
                                                              │
                                     Tableau Desktop / Cloud  (Amazon Athena connector)
```

Every nightly partition is a full snapshot, so you get **history for free**: the backlog on any
past day is just `WHERE dt = that_day`.

## Connecting Tableau to Athena (production)

1. Install the Amazon Athena JDBC driver for Tableau (Tableau shows a download link the first time).
2. Ask an admin to add your Tableau identity to the IAM group from `terraform output tableau_readers_group`.
3. In Tableau: **Connect → To a Server → Amazon Athena**
   | Field | Value |
   |---|---|
   | Server | `athena.<region>.amazonaws.com` |
   | Port | `443` |
   | S3 Staging Directory | `terraform output athena_results_location` |
   | Workgroup (Advanced / properties file) | `terraform output athena_workgroup` |
   | Catalog / Database | `AwsDataCatalog` / `terraform output glue_database` |
4. Run [`reporting/athena_views.sql`](../reporting/athena_views.sql) once in the Athena console and
   build dashboards on the views (`service_requests_current`, `backlog_daily`, `resolutions`,
   `stage_durations`, `asset_failures`) rather than the raw tables. `asset_failures` drives a
   repair-vs-replace view: assets with 3+ failures in 180 days are flagged.
5. For Tableau Cloud, publish the data source with an **extract refreshed daily at 04:00 UTC**
   (after the 02:45 export). Extracts keep dashboards fast and Athena costs near zero.

## Trying it locally (no AWS)

```bash
cd services/ops
go run ./cmd/parkops-ops export --db ../../src/ParkOps.Api/parkops.dev.db --dir ../../reporting-out --gzip=false
```

Open `reporting-out/service_requests/dt=<today>/service_requests.json` with Tableau's **JSON
file** connector (works in Tableau Public too) and relate `request_events.json` on `tracking_code`.

## Data dictionary

### `service_requests` (one row per primary request per snapshot day)

| Column | Type | Notes |
|---|---|---|
| tracking_code | string | Public reference, e.g. `PK-7K3M9Q2X`. Join key. |
| category | string | `FallenTree`, `BrokenPlayEquipment`, `Lighting`, … |
| status | string | `Submitted` → `Triaged` → `Assigned` → `InProgress` → `Resolved` → `Closed` (or `Rejected`) |
| asset_tag / asset_kind | string | Asset the report was linked to (e.g. `RP-L01`, `LightPole`), null if none. Use for repeat-failure views |
| source | string | `Resident` report or `Preventive` scheduled maintenance |
| is_open | boolean | Submitted/Triaged/Assigned/InProgress |
| is_safety_hazard | boolean | Resident or staff flagged a hazard (SLA capped at 4h) |
| priority_score | int | 0–100, see `PriorityCalculator` |
| report_count | int | Residents who reported the same problem (duplicates merged) |
| latitude, longitude | double | Use for map marks; set geographic roles in Tableau |
| park_name, district | string | Null when reported outside any park boundary |
| crew_name | string | Assigned crew |
| created_at_utc, sla_due_at_utc, resolved_at_utc | timestamp | UTC |
| sla_breached | boolean | Set by the SLA monitor once due time passes while open |
| hours_to_resolve | double | Null until resolved |
| met_sla | boolean | Null until resolved |
| dt | date | Snapshot partition |

### `request_events`

| Column | Type | Notes |
|---|---|---|
| tracking_code | string | Join to `service_requests` |
| event_type | string | `created`, `assigned`, `status_changed`, `duplicate_report`, `sla_breached` |
| from_status, to_status | string | For status changes |
| actor_role | string | `resident`, `staff` or `system` (usernames are not exported) |
| at_utc | timestamp | |

Deliberately **excluded**: reporter contact, free-text descriptions and resolution notes (may
contain PII), staff usernames.

## Calculated fields

Paste into Tableau (**Analysis → Create Calculated Field**):

```text
SLA Compliance %        AVG(IF [met_sla] THEN 1 ELSE 0 END)
Median Hours to Resolve MEDIAN([hours_to_resolve])
Open Backlog            SUM(IF [is_open] THEN 1 ELSE 0 END)
Breach Rate (open)      SUM(IF [is_open] AND [sla_breached] THEN 1 ELSE 0 END) / [Open Backlog]
Age (days, open)        IF [is_open] THEN DATEDIFF('hour', [created_at_utc], NOW()) / 24 END
Resident Demand         SUM([report_count])
Hazard Flag             IF [is_safety_hazard] THEN "Safety hazard" ELSE "Standard" END
SLA Status              IF ISNULL([resolved_at_utc]) THEN (IF [sla_breached] THEN "Open – breached" ELSE "Open – on track" END)
                        ELSEIF [met_sla] THEN "Resolved – met" ELSE "Resolved – late" END
```

## Recommended dashboards

1. **Operations overview** (daily stand-up)
   KPI tiles (Open Backlog, open hazards, Breach Rate, SLA Compliance % 30d) · bar of open
   backlog by park coloured by `SLA Status` · table of the 20 oldest open items.
2. **SLA performance** (monthly report to council)
   Line of weekly SLA Compliance % by category from `resolutions` · box plot of
   `hours_to_resolve` by category · reference line at the SLA target.
3. **Backlog trend** (`backlog_daily`)
   Area chart of open requests per district over time; dual axis with `open_breached`.
4. **Problem hotspots** (capital planning)
   Map of request points (density marks) sized by `Resident Demand`, filtered to the last
   180 days; drill into a park to see category mix. Pairs with the DBSCAN hotspots in the
   staff console, which show the *current* clusters.
5. **Crew throughput** (`resolutions`, `stage_durations`)
   Resolved per crew per week · median hours in `Assigned` and `InProgress` by crew to find
   where work stalls.

## Cost and governance

- Athena charges by data scanned; JSON partitions are tiny (MBs) and Tableau extracts query
  once a day, so expect cents per month. The workgroup hard-caps any query at 1 GiB.
- Query results expire after 7 days; the reporting bucket keeps full history.
- Access is read-only and scoped to the reporting database and bucket via
  `aws_iam_policy.tableau_reader`.
