// Command parkops-ops runs ParkOps operational jobs on the application host:
//
//	parkops-ops backup       [--db PATH] (--bucket NAME | --dir PATH) [--label nightly]
//	parkops-ops list-backups (--bucket NAME | --dir PATH)
//	parkops-ops restore      [--db PATH] (--bucket NAME | --dir PATH) --key sqlite/...db.gz
//	parkops-ops export       [--db PATH] (--bucket NAME | --dir PATH) [--date YYYY-MM-DD] [--gzip=true]
//
// In production it runs as a container from cron and before each deploy, with AWS
// credentials and region from the EC2 instance profile (IMDSv2).
package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"log/slog"
	"os"
	"os/signal"
	"syscall"
	"text/tabwriter"
	"time"

	"github.com/aws/aws-sdk-go-v2/config"
	"github.com/aws/aws-sdk-go-v2/service/s3"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/backup"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/export"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/store"
)

var version = "dev"

const usage = `parkops-ops %s: ParkOps operational jobs

Commands:
  backup        Snapshot the database, verify it, gzip and upload
  list-backups  List backups, newest first
  restore       Download, verify and swap in a backup (stop the API first)
  export        Write PII-free reporting tables for Tableau (Athena or local JSON)

Run 'parkops-ops <command> -h' for flags.
`

func main() {
	log := slog.New(slog.NewJSONHandler(os.Stderr, nil))
	if len(os.Args) < 2 {
		fmt.Fprintf(os.Stderr, usage, version)
		os.Exit(2)
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()

	if err := run(ctx, os.Args[1], os.Args[2:], log); err != nil {
		log.Error("command failed", "command", os.Args[1], "err", err)
		os.Exit(1)
	}
}

func run(ctx context.Context, cmd string, args []string, log *slog.Logger) error {
	fs := flag.NewFlagSet(cmd, flag.ExitOnError)
	db := fs.String("db", envOr("PARKOPS_DB", "/data/parkops.db"), "path to the SQLite database")
	bucket := fs.String("bucket", "", "S3 bucket (production)")
	dir := fs.String("dir", "", "local directory instead of S3 (development, Tableau Desktop)")

	switch cmd {
	case "backup":
		label := fs.String("label", "nightly", "label appended to the backup name")
		_ = fs.Parse(args)
		st, err := openStore(ctx, *bucket, *dir)
		if err != nil {
			return err
		}
		key, err := backup.Run(ctx, *db, st, *label, time.Now())
		if err != nil {
			return err
		}
		log.Info("backup uploaded", "uri", st.URI(key))

	case "list-backups":
		_ = fs.Parse(args)
		st, err := openStore(ctx, *bucket, *dir)
		if err != nil {
			return err
		}
		objs, err := backup.List(ctx, st)
		if err != nil {
			return err
		}
		tw := tabwriter.NewWriter(os.Stdout, 0, 4, 2, ' ', 0)
		fmt.Fprintln(tw, "KEY\tSIZE\tMODIFIED")
		for _, o := range objs {
			fmt.Fprintf(tw, "%s\t%d\t%s\n", o.Key, o.Size, o.LastModified.UTC().Format(time.RFC3339))
		}
		return tw.Flush()

	case "restore":
		key := fs.String("key", "", "backup object key, e.g. sqlite/20261218T021500Z-nightly.db.gz")
		_ = fs.Parse(args)
		if *key == "" {
			return errors.New("--key is required (see list-backups)")
		}
		st, err := openStore(ctx, *bucket, *dir)
		if err != nil {
			return err
		}
		kept, err := backup.Restore(ctx, st, *key, *db, time.Now())
		if err != nil {
			return err
		}
		log.Info("database restored", "from", st.URI(*key), "previous_kept_at", kept)

	case "export":
		date := fs.String("date", time.Now().UTC().Format("2006-01-02"), "snapshot partition date (UTC)")
		gz := fs.Bool("gzip", true, "gzip the JSON Lines files (use --gzip=false for Tableau Desktop)")
		_ = fs.Parse(args)
		d, err := time.Parse("2006-01-02", *date)
		if err != nil {
			return fmt.Errorf("--date: %w", err)
		}
		st, err := openStore(ctx, *bucket, *dir)
		if err != nil {
			return err
		}
		res, err := export.Run(ctx, *db, st, d, *gz)
		if err != nil {
			return err
		}
		for key, rows := range res.Files {
			log.Info("reporting table exported", "uri", st.URI(key), "rows", rows)
		}

	case "version", "-v", "--version":
		fmt.Println(version)

	default:
		fmt.Fprintf(os.Stderr, usage, version)
		return fmt.Errorf("unknown command %q", cmd)
	}
	return nil
}

func openStore(ctx context.Context, bucket, dir string) (store.Store, error) {
	switch {
	case bucket != "" && dir != "":
		return nil, errors.New("use either --bucket or --dir, not both")
	case dir != "":
		return store.Local{Root: dir}, nil
	case bucket != "":
		cfg, err := config.LoadDefaultConfig(ctx, config.WithEC2IMDSRegion())
		if err != nil {
			return nil, fmt.Errorf("aws config: %w", err)
		}
		return store.S3{Client: s3.NewFromConfig(cfg), Bucket: bucket}, nil
	default:
		return nil, errors.New("one of --bucket or --dir is required")
	}
}

func envOr(k, def string) string {
	if v := os.Getenv(k); v != "" {
		return v
	}
	return def
}
