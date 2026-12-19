package export

import (
	"bufio"
	"compress/gzip"
	"context"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/store"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/testdata"
)

func readJSONL(t *testing.T, path string, gz bool) []map[string]any {
	t.Helper()
	f, err := os.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	defer f.Close()
	var sc *bufio.Scanner
	if gz {
		zr, err := gzip.NewReader(f)
		if err != nil {
			t.Fatal(err)
		}
		sc = bufio.NewScanner(zr)
	} else {
		sc = bufio.NewScanner(f)
	}
	var rows []map[string]any
	for sc.Scan() {
		var m map[string]any
		if err := json.Unmarshal(sc.Bytes(), &m); err != nil {
			t.Fatalf("invalid JSON line %q: %v", sc.Text(), err)
		}
		rows = append(rows, m)
	}
	return rows
}

func TestExportProducesTypedPIIFreeRows(t *testing.T) {
	dbPath, db := testdata.NewDB(t)
	testdata.Seed(t, db)
	out := t.TempDir()

	res, err := Run(context.Background(), dbPath, store.Local{Root: out}, time.Date(2026, 6, 10, 0, 0, 0, 0, time.UTC), true)
	if err != nil {
		t.Fatal(err)
	}
	if res.Files["service_requests/dt=2026-06-10/service_requests.json.gz"] != 3 {
		t.Fatalf("expected 3 primary requests (duplicate excluded), got %v", res.Files)
	}

	rows := readJSONL(t, filepath.Join(out, "service_requests/dt=2026-06-10/service_requests.json.gz"), true)
	byCode := map[string]map[string]any{}
	for _, r := range rows {
		byCode[r["tracking_code"].(string)] = r
	}

	open := byCode["PK-OPEN0001"]
	if open["asset_tag"] != nil {
		t.Fatalf("unlinked request should have null asset_tag: %v", open["asset_tag"])
	}
	if open["is_open"] != true || open["is_safety_hazard"] != true || open["resolved_at_utc"] != nil || open["met_sla"] != nil {
		t.Fatalf("open row wrong: %v", open)
	}
	met := byCode["PK-MET00002"]
	if met["met_sla"] != true || met["hours_to_resolve"] != 26.5 || met["crew_name"] != "Facilities" ||
		met["asset_tag"] != "RP-L01" || met["asset_kind"] != "LightPole" {
		t.Fatalf("met row wrong: %v", met)
	}
	if met["created_at_utc"] != "2026-06-01 08:00:00" {
		t.Fatalf("fractional EF timestamp should normalise to Hive format, got %v", met["created_at_utc"])
	}
	if late := byCode["PK-LATE0003"]; late["met_sla"] != false || late["sla_breached"] != true {
		t.Fatalf("late row wrong: %v", late)
	}

	raw, _ := json.Marshal(rows)
	for _, leak := range []string{"parent@example.com", "secret description", "internal notes"} {
		if strings.Contains(string(raw), leak) {
			t.Fatalf("PII/free text leaked into export: %q", leak)
		}
	}

	events := readJSONL(t, filepath.Join(out, "request_events/dt=2026-06-10/request_events.json.gz"), true)
	if len(events) != 3 {
		t.Fatalf("expected 3 events, got %d", len(events))
	}
	roles := map[string]bool{}
	for _, e := range events {
		roles[e["actor_role"].(string)] = true
		if e["actor_role"] == "jdoe" {
			t.Fatal("staff username leaked")
		}
	}
	if !roles["staff"] || !roles["resident"] || !roles["system"] {
		t.Fatalf("roles not mapped: %v", roles)
	}
}

func TestUncompressedLocalExportForTableauDesktop(t *testing.T) {
	dbPath, db := testdata.NewDB(t)
	testdata.Seed(t, db)
	out := t.TempDir()
	if _, err := Run(context.Background(), dbPath, store.Local{Root: out}, time.Now(), false); err != nil {
		t.Fatal(err)
	}
	matches, _ := filepath.Glob(filepath.Join(out, "service_requests", "dt=*", "service_requests.json"))
	if len(matches) != 1 || len(readJSONL(t, matches[0], false)) != 3 {
		t.Fatalf("expected one plain JSONL file with 3 rows, got %v", matches)
	}
}

func TestParseTime(t *testing.T) {
	for _, s := range []string{"2026-06-01 08:00:00", "2026-06-01 08:00:00.1234567", "2026-06-01T08:00:00Z"} {
		got, err := ParseTime(s)
		if err != nil || got.Format(HiveTimestamp) != "2026-06-01 08:00:00" {
			t.Errorf("ParseTime(%q) = %v, %v", s, got, err)
		}
	}
	if _, err := ParseTime("yesterday"); err == nil {
		t.Error("expected error for garbage")
	}
}

func TestActorRole(t *testing.T) {
	cases := map[string]string{"resident": "resident", "system": "system", "supervisor": "staff", "tech": "staff"}
	for in, want := range cases {
		if got := ActorRole(in); got != want {
			t.Errorf("ActorRole(%q) = %q, want %q", in, got, want)
		}
	}
}
