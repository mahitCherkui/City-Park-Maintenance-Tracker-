package backup

import (
	"context"
	"database/sql"
	"os"
	"strings"
	"testing"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/store"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/testdata"
	_ "modernc.org/sqlite"
)

func count(t *testing.T, path string) int {
	t.Helper()
	db, err := sql.Open("sqlite", "file:"+path+"?mode=ro")
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	var n int
	if err := db.QueryRow("SELECT COUNT(*) FROM ServiceRequests").Scan(&n); err != nil {
		t.Fatal(err)
	}
	return n
}

func TestBackupRestoreRoundTrip(t *testing.T) {
	ctx := context.Background()
	dbPath, db := testdata.NewDB(t)
	testdata.Seed(t, db)
	st := store.Local{Root: t.TempDir()}
	t0 := time.Date(2026, 6, 1, 2, 15, 0, 0, time.UTC)

	key, err := Run(ctx, dbPath, st, "nightly", t0)
	if err != nil {
		t.Fatal(err)
	}
	if key != "sqlite/20260601T021500Z-nightly.db.gz" {
		t.Fatalf("unexpected key %s", key)
	}
	if _, err := Run(ctx, dbPath, st, "pre-deploy-abc123", t0.Add(time.Hour)); err != nil {
		t.Fatal(err)
	}

	list, err := List(ctx, st)
	if err != nil || len(list) != 2 || !strings.Contains(list[0].Key, "pre-deploy") {
		t.Fatalf("expected newest first, got %v %v", list, err)
	}

	// Simulate data loss, then restore the nightly backup.
	// (Children first: the schema enforces the API's foreign keys.)
	for _, q := range []string{
		"DELETE FROM RequestEvents",
		"DELETE FROM ServiceRequests WHERE DuplicateOfId IS NOT NULL",
		"DELETE FROM ServiceRequests",
	} {
		if _, err := db.Exec(q); err != nil {
			t.Fatal(err)
		}
	}
	db.Close()
	kept, err := Restore(ctx, st, key, dbPath, t0.Add(2*time.Hour))
	if err != nil {
		t.Fatal(err)
	}
	if got := count(t, dbPath); got != 4 {
		t.Fatalf("restored db should have 4 requests, got %d", got)
	}
	if kept == "" || count(t, kept) != 0 {
		t.Fatalf("previous db should be kept aside (empty after the simulated loss), kept=%q", kept)
	}
}

func TestRestoreRejectsCorruptBackup(t *testing.T) {
	ctx := context.Background()
	dir := t.TempDir()
	st := store.Local{Root: dir}
	if err := os.MkdirAll(dir+"/sqlite", 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(dir+"/sqlite/bad.db.gz", []byte("definitely not gzip"), 0o644); err != nil {
		t.Fatal(err)
	}
	target := dir + "/live.db"
	if err := os.WriteFile(target, []byte("live"), 0o644); err != nil {
		t.Fatal(err)
	}

	if _, err := Restore(ctx, st, "sqlite/bad.db.gz", target, time.Now()); err == nil {
		t.Fatal("expected corrupt backup to be rejected")
	}
	if b, _ := os.ReadFile(target); string(b) != "live" {
		t.Fatal("live database must be untouched when restore fails")
	}
}

func TestRejectsUnsafeLabels(t *testing.T) {
	dbPath, _ := testdata.NewDB(t)
	for _, label := range []string{"", "../etc", "a b", strings.Repeat("x", 65)} {
		if _, err := Run(context.Background(), dbPath, store.Local{Root: t.TempDir()}, label, time.Now()); err == nil {
			t.Errorf("label %q should be rejected", label)
		}
	}
}
