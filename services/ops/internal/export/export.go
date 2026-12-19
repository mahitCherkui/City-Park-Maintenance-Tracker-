// Package export produces the curated, PII-free reporting tables that feed Tableau
// (via S3 -> Glue -> Athena) as gzip JSON Lines partitioned by snapshot date.
//
// Output schema must match infra/terraform/reporting.tf. Reporter contact details, free-text
// descriptions, resolution notes and staff usernames are never exported.
package export

import (
	"bytes"
	"compress/gzip"
	"context"
	"database/sql"
	"encoding/json"
	"fmt"
	"math"
	"os"
	"path/filepath"
	"strings"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/snapshot"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/store"
)

// HiveTimestamp is the format the Glue JSON SerDe is configured to parse.
const HiveTimestamp = "2006-01-02 15:04:05"

// ServiceRequest is one row of the service_requests table.
type ServiceRequest struct {
	TrackingCode   string   `json:"tracking_code"`
	Category       string   `json:"category"`
	Status         string   `json:"status"`
	Source         string   `json:"source"`
	IsOpen         bool     `json:"is_open"`
	IsSafetyHazard bool     `json:"is_safety_hazard"`
	PriorityScore  int      `json:"priority_score"`
	ReportCount    int      `json:"report_count"`
	Latitude       float64  `json:"latitude"`
	Longitude      float64  `json:"longitude"`
	ParkName       *string  `json:"park_name"`
	District       *string  `json:"district"`
	CrewName       *string  `json:"crew_name"`
	AssetTag       *string  `json:"asset_tag"`
	AssetKind      *string  `json:"asset_kind"`
	CreatedAtUTC   string   `json:"created_at_utc"`
	SLADueAtUTC    string   `json:"sla_due_at_utc"`
	ResolvedAtUTC  *string  `json:"resolved_at_utc"`
	SLABreached    bool     `json:"sla_breached"`
	HoursToResolve *float64 `json:"hours_to_resolve"`
	MetSLA         *bool    `json:"met_sla"`
}

// RequestEvent is one row of the request_events table.
type RequestEvent struct {
	TrackingCode string  `json:"tracking_code"`
	EventType    string  `json:"event_type"`
	FromStatus   *string `json:"from_status"`
	ToStatus     *string `json:"to_status"`
	ActorRole    string  `json:"actor_role"`
	AtUTC        string  `json:"at_utc"`
}

var openStatuses = map[string]bool{"Submitted": true, "Triaged": true, "Assigned": true, "InProgress": true}

// Result summarises one export run.
type Result struct {
	Date  string
	Files map[string]int // object key -> rows
}

// Run snapshots the database and writes both tables for date (YYYY-MM-DD) to the store.
func Run(ctx context.Context, dbPath string, st store.Store, date time.Time, compress bool) (Result, error) {
	dir, err := os.MkdirTemp("", "parkops-export-")
	if err != nil {
		return Result{}, err
	}
	defer os.RemoveAll(dir)

	snap := filepath.Join(dir, "snap.db")
	if err := snapshot.Take(ctx, dbPath, snap); err != nil {
		return Result{}, err
	}
	db, err := snapshot.Open(snap, true)
	if err != nil {
		return Result{}, err
	}
	defer db.Close()

	reqs, err := ServiceRequests(ctx, db)
	if err != nil {
		return Result{}, err
	}
	events, err := RequestEvents(ctx, db)
	if err != nil {
		return Result{}, err
	}

	res := Result{Date: date.Format("2006-01-02"), Files: map[string]int{}}
	for table, rows := range map[string][]any{"service_requests": toAny(reqs), "request_events": toAny(events)} {
		body, err := encodeJSONL(rows, compress)
		if err != nil {
			return res, err
		}
		name := table + ".json"
		if compress {
			name += ".gz"
		}
		key := fmt.Sprintf("%s/dt=%s/%s", table, res.Date, name)
		if err := st.Put(ctx, key, bytes.NewReader(body), "application/x-ndjson"); err != nil {
			return res, fmt.Errorf("upload %s: %w", key, err)
		}
		res.Files[key] = len(rows)
	}
	return res, nil
}

// ServiceRequests reads primary (non-duplicate) requests with park and crew names.
func ServiceRequests(ctx context.Context, db *sql.DB) ([]ServiceRequest, error) {
	rows, err := db.QueryContext(ctx, `
		SELECT r.TrackingCode, r.Category, r.Status, COALESCE(r.Source, 'Resident'), r.IsSafetyHazard,
		       r.PriorityScore, r.ReportCount, r.Latitude, r.Longitude,
		       p.Name, p.District, c.Name, a.Tag, a.Kind,
		       r.CreatedAtUtc, r.SlaDueAtUtc, r.ResolvedAtUtc, r.SlaBreached
		FROM ServiceRequests r
		LEFT JOIN Parks p ON p.Id = r.ParkId
		LEFT JOIN Crews c ON c.Id = r.AssignedCrewId
		LEFT JOIN Assets a ON a.Id = r.AssetId
		WHERE r.DuplicateOfId IS NULL
		ORDER BY r.CreatedAtUtc`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()

	var out []ServiceRequest
	for rows.Next() {
		var (
			r                    ServiceRequest
			park, district, crew sql.NullString
			assetTag, assetKind  sql.NullString
			created, due         string
			resolved             sql.NullString
			hazard, breached     int64
		)
		if err := rows.Scan(&r.TrackingCode, &r.Category, &r.Status, &r.Source, &hazard, &r.PriorityScore, &r.ReportCount,
			&r.Latitude, &r.Longitude, &park, &district, &crew, &assetTag, &assetKind, &created, &due, &resolved, &breached); err != nil {
			return nil, err
		}
		r.IsOpen = openStatuses[r.Status]
		r.IsSafetyHazard = hazard != 0
		r.SLABreached = breached != 0
		r.ParkName, r.District, r.CrewName = nullable(park), nullable(district), nullable(crew)
		r.AssetTag, r.AssetKind = nullable(assetTag), nullable(assetKind)

		createdAt, err := ParseTime(created)
		if err != nil {
			return nil, fmt.Errorf("%s created: %w", r.TrackingCode, err)
		}
		dueAt, err := ParseTime(due)
		if err != nil {
			return nil, fmt.Errorf("%s due: %w", r.TrackingCode, err)
		}
		r.CreatedAtUTC, r.SLADueAtUTC = createdAt.Format(HiveTimestamp), dueAt.Format(HiveTimestamp)

		if resolved.Valid {
			resolvedAt, err := ParseTime(resolved.String)
			if err != nil {
				return nil, fmt.Errorf("%s resolved: %w", r.TrackingCode, err)
			}
			s := resolvedAt.Format(HiveTimestamp)
			hours := math.Round(resolvedAt.Sub(createdAt).Hours()*100) / 100
			met := !resolvedAt.After(dueAt)
			r.ResolvedAtUTC, r.HoursToResolve, r.MetSLA = &s, &hours, &met
		}
		out = append(out, r)
	}
	return out, rows.Err()
}

// RequestEvents reads the lifecycle history, reducing staff identities to a role.
func RequestEvents(ctx context.Context, db *sql.DB) ([]RequestEvent, error) {
	rows, err := db.QueryContext(ctx, `
		SELECT r.TrackingCode, e.Type, e.FromStatus, e.ToStatus, e.Actor, e.AtUtc
		FROM RequestEvents e JOIN ServiceRequests r ON r.Id = e.ServiceRequestId
		ORDER BY e.AtUtc, e.Id`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()

	var out []RequestEvent
	for rows.Next() {
		var (
			e        RequestEvent
			from, to sql.NullString
			actor    string
			at       string
		)
		if err := rows.Scan(&e.TrackingCode, &e.EventType, &from, &to, &actor, &at); err != nil {
			return nil, err
		}
		e.FromStatus, e.ToStatus = nullable(from), nullable(to)
		e.ActorRole = ActorRole(actor)
		t, err := ParseTime(at)
		if err != nil {
			return nil, err
		}
		e.AtUTC = t.Format(HiveTimestamp)
		out = append(out, e)
	}
	return out, rows.Err()
}

// ActorRole maps an event actor to a non-identifying role.
func ActorRole(actor string) string {
	switch actor {
	case "resident", "system":
		return actor
	default:
		return "staff"
	}
}

// ParseTime accepts the formats EF Core's SQLite provider writes for DateTime.
func ParseTime(s string) (time.Time, error) {
	s = strings.TrimSpace(s)
	for _, layout := range []string{"2006-01-02 15:04:05.9999999", "2006-01-02 15:04:05", time.RFC3339Nano, "2006-01-02T15:04:05.9999999"} {
		if t, err := time.Parse(layout, s); err == nil {
			return t.UTC(), nil
		}
	}
	return time.Time{}, fmt.Errorf("unrecognised timestamp %q", s)
}

func nullable(s sql.NullString) *string {
	if !s.Valid {
		return nil
	}
	return &s.String
}

func toAny[T any](xs []T) []any {
	out := make([]any, len(xs))
	for i := range xs {
		out[i] = xs[i]
	}
	return out
}

func encodeJSONL(rows []any, compress bool) ([]byte, error) {
	var buf bytes.Buffer
	var w interface {
		Write([]byte) (int, error)
	} = &buf
	var zw *gzip.Writer
	if compress {
		zw, _ = gzip.NewWriterLevel(&buf, gzip.BestCompression)
		w = zw
	}
	enc := json.NewEncoder(w)
	for _, r := range rows {
		if err := enc.Encode(r); err != nil {
			return nil, err
		}
	}
	if zw != nil {
		if err := zw.Close(); err != nil {
			return nil, err
		}
	}
	return buf.Bytes(), nil
}
