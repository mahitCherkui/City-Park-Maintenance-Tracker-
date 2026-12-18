#!/usr/bin/env bash
# Online, consistent SQLite backup to S3. Runs nightly from cron and before every deploy.
#   backup.sh [label]
set -euo pipefail

APP_DIR=/opt/parkops
DB="$APP_DIR/data/parkops.db"
BUCKET="$(cat "$APP_DIR/backup-bucket")"
LABEL="${1:-nightly}"
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

[[ -f "$DB" ]] || { echo "no database at $DB yet; skipping"; exit 0; }

# .backup uses SQLite's online backup API: safe while the API is writing (WAL mode).
sqlite3 "$DB" ".backup '$TMP/parkops.db'"
[[ "$(sqlite3 "$TMP/parkops.db" "PRAGMA integrity_check;")" == "ok" ]] || { echo "integrity check failed" >&2; exit 1; }
gzip -9 "$TMP/parkops.db"

aws s3 cp --only-show-errors --sse AES256 "$TMP/parkops.db.gz" "s3://$BUCKET/sqlite/$STAMP-$LABEL.db.gz"
echo "backup uploaded: s3://$BUCKET/sqlite/$STAMP-$LABEL.db.gz"
