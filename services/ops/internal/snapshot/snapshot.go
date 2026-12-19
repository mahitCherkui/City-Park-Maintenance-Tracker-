// Package snapshot takes consistent point-in-time copies of the live SQLite database
// without blocking the API, using VACUUM INTO (which also compacts the copy).
package snapshot

import (
	"context"
	"database/sql"
	"fmt"
	"net/url"
	"strings"

	_ "modernc.org/sqlite" // pure-Go SQLite driver: no CGO, static binaries
)

// Open opens a SQLite database. readOnly opens with mode=ro so the tool can never write the live DB.
func Open(path string, readOnly bool) (*sql.DB, error) {
	q := url.Values{}
	q.Add("_pragma", "busy_timeout(10000)")
	if readOnly {
		q.Add("mode", "ro")
	}
	db, err := sql.Open("sqlite", "file:"+path+"?"+q.Encode())
	if err != nil {
		return nil, err
	}
	db.SetMaxOpenConns(1)
	return db, nil
}

// Take writes a consistent copy of src to dest and verifies it.
func Take(ctx context.Context, src, dest string) error {
	db, err := Open(src, true)
	if err != nil {
		return err
	}
	defer db.Close()
	if _, err := db.ExecContext(ctx, "VACUUM INTO '"+strings.ReplaceAll(dest, "'", "''")+"'"); err != nil {
		return fmt.Errorf("snapshot %s: %w", src, err)
	}
	return Verify(ctx, dest)
}

// Verify runs PRAGMA integrity_check and fails unless SQLite reports "ok".
func Verify(ctx context.Context, path string) error {
	db, err := Open(path, true)
	if err != nil {
		return err
	}
	defer db.Close()
	var result string
	if err := db.QueryRowContext(ctx, "PRAGMA integrity_check").Scan(&result); err != nil {
		return fmt.Errorf("integrity check %s: %w", path, err)
	}
	if result != "ok" {
		return fmt.Errorf("integrity check %s failed: %s", path, result)
	}
	return nil
}
