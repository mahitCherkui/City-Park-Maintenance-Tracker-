// Package backup implements gzip-compressed, integrity-checked SQLite backups and restores.
package backup

import (
	"compress/gzip"
	"context"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/snapshot"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/store"
)

// Prefix is where backups live in the store.
const Prefix = "sqlite/"

var labelRe = regexp.MustCompile(`^[a-zA-Z0-9._-]{1,64}$`)

// Run snapshots dbPath, compresses it and uploads it. It returns the object key.
func Run(ctx context.Context, dbPath string, st store.Store, label string, now time.Time) (string, error) {
	if !labelRe.MatchString(label) {
		return "", fmt.Errorf("invalid label %q", label)
	}
	if _, err := os.Stat(dbPath); err != nil {
		return "", fmt.Errorf("database not found: %w", err)
	}
	dir, err := os.MkdirTemp("", "parkops-backup-")
	if err != nil {
		return "", err
	}
	defer os.RemoveAll(dir)

	snap := filepath.Join(dir, "parkops.db")
	if err := snapshot.Take(ctx, dbPath, snap); err != nil {
		return "", err
	}
	gz := snap + ".gz"
	if err := gzipFile(snap, gz); err != nil {
		return "", err
	}
	f, err := os.Open(gz)
	if err != nil {
		return "", err
	}
	defer f.Close()

	key := fmt.Sprintf("%s%s-%s.db.gz", Prefix, now.UTC().Format("20060102T150405Z"), label)
	if err := st.Put(ctx, key, f, "application/gzip"); err != nil {
		return "", fmt.Errorf("upload %s: %w", key, err)
	}
	return key, nil
}

// List returns backups newest first.
func List(ctx context.Context, st store.Store) ([]store.Object, error) {
	objs, err := st.List(ctx, Prefix)
	if err != nil {
		return nil, err
	}
	out := objs[:0]
	for _, o := range objs {
		if strings.HasSuffix(o.Key, ".db.gz") {
			out = append(out, o)
		}
	}
	sort.Slice(out, func(i, j int) bool { return out[i].Key > out[j].Key }) // timestamped keys sort chronologically
	return out, nil
}

// Restore downloads key, verifies it and atomically replaces dbPath. The previous database (and
// its WAL/SHM files) are kept beside it with a .replaced-<ts> suffix. Stop the API first.
func Restore(ctx context.Context, st store.Store, key, dbPath string, now time.Time) (string, error) {
	rc, err := st.Get(ctx, key)
	if err != nil {
		return "", err
	}
	defer rc.Close()

	staged := dbPath + ".restore-staging"
	if err := gunzipTo(rc, staged); err != nil {
		os.Remove(staged)
		return "", err
	}
	if err := snapshot.Verify(ctx, staged); err != nil {
		os.Remove(staged)
		return "", err
	}

	kept := ""
	if _, err := os.Stat(dbPath); err == nil {
		kept = fmt.Sprintf("%s.replaced-%s", dbPath, now.UTC().Format("20060102T150405Z"))
		if err := os.Rename(dbPath, kept); err != nil {
			return "", err
		}
		for _, sfx := range []string{"-wal", "-shm"} {
			if _, err := os.Stat(dbPath + sfx); err == nil {
				if err := os.Rename(dbPath+sfx, kept+sfx); err != nil {
					return "", err
				}
			}
		}
	}
	return kept, os.Rename(staged, dbPath)
}

func gzipFile(src, dst string) error {
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	out, err := os.Create(dst)
	if err != nil {
		return err
	}
	zw, _ := gzip.NewWriterLevel(out, gzip.BestCompression)
	if _, err := io.Copy(zw, in); err != nil {
		out.Close()
		return err
	}
	if err := zw.Close(); err != nil {
		out.Close()
		return err
	}
	return out.Close()
}

func gunzipTo(r io.Reader, dst string) error {
	zr, err := gzip.NewReader(r)
	if err != nil {
		return fmt.Errorf("not a gzip backup: %w", err)
	}
	defer zr.Close()
	out, err := os.Create(dst)
	if err != nil {
		return err
	}
	// Cap decompressed size (2 GiB) to guard against decompression bombs.
	if _, err := io.Copy(out, io.LimitReader(zr, 2<<30)); err != nil {
		out.Close()
		return err
	}
	return out.Close()
}
