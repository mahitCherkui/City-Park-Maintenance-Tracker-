// Package testdata builds SQLite fixtures with the real production schema, generated from the
// API's EF Core migrations (`dotnet ef migrations script`), so the Go tooling is tested
// against exactly what the C# service writes.
package testdata

import (
	"database/sql"
	_ "embed"
	"path/filepath"
	"testing"

	_ "modernc.org/sqlite"
)

//go:embed schema.sql
var schema string

// NewDB creates a migrated database file in t.TempDir() and returns its path and a handle.
func NewDB(t *testing.T) (string, *sql.DB) {
	t.Helper()
	path := filepath.Join(t.TempDir(), "parkops.db")
	db, err := sql.Open("sqlite", "file:"+path)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { db.Close() })
	if _, err := db.Exec(schema); err != nil {
		t.Fatalf("apply schema: %v", err)
	}
	if _, err := db.Exec("PRAGMA journal_mode=WAL"); err != nil {
		t.Fatal(err)
	}
	return path, db
}

// Seed inserts a small, realistic dataset: one park, one crew, an open hazard, a resolved
// request that met SLA, a late one, and a duplicate that must not be exported.
func Seed(t *testing.T, db *sql.DB) {
	t.Helper()
	stmts := []string{
		`INSERT INTO Parks (Id, Name, District, AreaAcres, BoundaryJson) VALUES (1, 'Riverside Park', 'Downtown', 52.4, '[]')`,
		`INSERT INTO Assets (Id, ParkId, Kind, Tag, Name, Latitude, Longitude, Active) VALUES (1, 1, 'LightPole', 'RP-L01', 'Path light', 40.01, -105.27, 1)`,
		`INSERT INTO Crews (Id, Name, SkillsCsv, DepotLatitude, DepotLongitude, ShiftMinutes, Active) VALUES (1, 'Facilities', 'Lighting', 40.0, -105.0, 480, 1)`,
		req("11111111-0000-0000-0000-000000000001", "PK-OPEN0001", "BrokenPlayEquipment", "Submitted", 1, "NULL", "2026-06-01 08:00:00", "2026-06-01 12:00:00", "NULL", 0, "'parent@example.com'", "NULL"),
		req("11111111-0000-0000-0000-000000000002", "PK-MET00002", "Lighting", "Closed", 0, "1", "2026-06-01 08:00:00.1234567", "2026-06-04 08:00:00", "'2026-06-02 10:30:00'", 0, "NULL", "NULL"),
		req("11111111-0000-0000-0000-000000000003", "PK-LATE0003", "Lighting", "Resolved", 0, "1", "2026-06-01 08:00:00", "2026-06-04 08:00:00", "'2026-06-05 08:00:00'", 1, "NULL", "NULL"),
		req("11111111-0000-0000-0000-000000000004", "PK-DUPE0004", "Lighting", "Duplicate", 0, "NULL", "2026-06-01 09:00:00", "2026-06-04 09:00:00", "NULL", 0, "NULL", "'11111111-0000-0000-0000-000000000002'"),
		`INSERT INTO RequestEvents (ServiceRequestId, Type, FromStatus, ToStatus, Actor, Note, AtUtc) VALUES
			('11111111-0000-0000-0000-000000000002', 'created', NULL, 'Submitted', 'resident', NULL, '2026-06-01 08:00:00'),
			('11111111-0000-0000-0000-000000000002', 'assigned', 'Submitted', 'Assigned', 'jdoe', 'Assigned to Facilities', '2026-06-01 09:00:00'),
			('11111111-0000-0000-0000-000000000003', 'sla_breached', NULL, NULL, 'system', NULL, '2026-06-04 08:05:00')`,
	}
	stmts = append(stmts, `UPDATE ServiceRequests SET AssetId = 1 WHERE TrackingCode IN ('PK-MET00002', 'PK-LATE0003')`)
	for _, s := range stmts {
		if _, err := db.Exec(s); err != nil {
			t.Fatalf("seed: %v\n%s", err, s)
		}
	}
}

func req(id, code, cat, status string, hazard int, crew, created, due, resolved string, breached int, contact, dupOf string) string {
	return `INSERT INTO ServiceRequests (Id, TrackingCode, Category, Description, Latitude, Longitude, IsSafetyHazard,
		ReporterContact, ParkId, Status, Source, PriorityScore, ReportCount, DuplicateOfId, AssignedCrewId, ResolutionNotes,
		CreatedAtUtc, UpdatedAtUtc, SlaDueAtUtc, ResolvedAtUtc, SlaBreached, ConcurrencyStamp, MaintenanceScheduleId)
		VALUES ('` + id + `', '` + code + `', '` + cat + `', 'secret description text', 40.01, -105.27, ` + itoa(hazard) + `,
		` + contact + `, 1, '` + status + `', 'Resident', 50, 1, ` + dupOf + `, ` + crew + `, 'internal notes',
		'` + created + `', '` + created + `', '` + due + `', ` + resolved + `, ` + itoa(breached) + `, '00000000-0000-0000-0000-000000000000', NULL)`
}

func itoa(i int) string { return string(rune('0' + i)) }
