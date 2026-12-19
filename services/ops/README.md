# parkops-ops

Go CLI for ParkOps operational jobs. Static binary (pure-Go SQLite, no CGO), shipped as the
`parkops-ops` container and run by cron and `deploy.sh` on the EC2 host.

| Command | What it does |
|---|---|
| `backup --bucket B [--label L]` | `VACUUM INTO` snapshot of the live DB (WAL-safe, non-blocking) → `PRAGMA integrity_check` → gzip → S3 (SSE) |
| `list-backups --bucket B` | Backups newest first |
| `restore --bucket B --key K` | Download → decompress (size-capped) → integrity check → atomic swap; previous DB kept as `.replaced-<ts>` |
| `export --bucket B [--date D]` | PII-free reporting tables for Tableau as JSON Lines partitioned by `dt=` (see docs/TABLEAU.md) |

Every command also accepts `--dir PATH` instead of `--bucket` to use a local folder.

```bash
# Local Tableau Desktop export from a dev database
go run ./cmd/parkops-ops export --db ../../src/ParkOps.Api/parkops.dev.db --dir ../../reporting-out --gzip=false
```

## Tests and the shared schema

Tests build SQLite fixtures from `internal/testdata/schema.sql`, which is generated from the
API's EF Core migrations, so the Go code is tested against exactly what the C# service writes.
CI fails if it drifts. After adding a migration, regenerate it from the repo root:

```bash
dotnet ef migrations script --project src/ParkOps.Api --output services/ops/internal/testdata/schema.sql
sed -i '' '1s/^\xEF\xBB\xBF//' services/ops/internal/testdata/schema.sql   # strip BOM (GNU sed: -i without '')
```
