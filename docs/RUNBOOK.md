# Runbook

On-call guide for ParkOps production. All host access is via **SSM Session Manager**:

```bash
aws ssm start-session --target "$(terraform -chdir=infra/terraform output -raw instance_id)"
```

```bash
cd /opt/parkops && sudo docker compose -f docker-compose.prod.yml ps
```

Useful places: CloudWatch dashboard (`terraform output ops_dashboard_url`), log groups
`/parkops/api`, `/parkops/dispatcher`, `/parkops/caddy`, GitHub Actions → Deploy run summary.

---

## 1. A deploy failed

The pipeline already tried to roll back. Read the **"Ship deploy bundle and roll out via SSM"**
step output; it contains `deploy.sh` logs and the last 80 API log lines.

| Symptom in log | Likely cause | Action |
|---|---|---|
| `rollback to <tag> succeeded` | New release unhealthy; old one restored | Site is up. Fix forward on a branch; reproduce with `docker compose up` locally |
| `Jwt:SigningKey must be at least 32 bytes` | SSM parameter missing/short | `aws ssm put-parameter --name /parkops/prod/jwt-signing-key --type SecureString --overwrite --value "$(openssl rand -hex 32)"`, then redeploy |
| `unable to open database file` | `/opt/parkops/data` permissions | `sudo chown 1654:1654 /opt/parkops/data` |
| `Applying N migration(s)` then crash | Bad migration | Rollback restores the old image; restore the `pre-deploy-<tag>` backup (§4) since migrations are forward-only |
| `pull access denied` / `manifest unknown` | Image not pushed or wrong tag | Check ECR for the tag; re-run the Deploy workflow |
| `no space left on device` | Old images/logs | `sudo docker system prune -af --filter until=72h` |
| SSM step timed out | Host unreachable or SSM agent down | Check EC2 status checks; reboot via console if needed |
| `CRITICAL: rollback ... also unhealthy` | Shared dependency broke (disk, DB, config) | Go to §2 |

**Manual rollback** to any earlier image: Actions → Deploy → *Run workflow* → enter the
12-char SHA tag of the last good release (listed in previous run summaries or ECR).

## 2. Site is down / `/health/ready` failing

1. `curl -s localhost/health/ready | jq` on the host: shows each dependency.
   - `database: Unhealthy` → disk full (`df -h`), file permissions, or corruption (§4).
   - `dispatcher: Degraded` → routing uses the fallback planner; residents are unaffected.
     `docker compose restart dispatcher`; check `/parkops/dispatcher` logs.
2. `docker compose ps`: any container restarting? `docker compose logs --tail=200 api`.
3. Caddy errors about certificates → DNS for `site-address` must point at the Elastic IP;
   ACME rate limits recover within an hour.
4. Host itself unhealthy → the status-check alarms auto-reboot/recover. If not, stop/start the
   instance (the EIP and root volume persist).

## 3. Elevated errors or 5xx alarm

CloudWatch Logs Insights on `/parkops/api`:

```
fields @timestamp, Message, Exception, Scopes.0.CorrelationId
| filter LogLevel in ['Error','Critical']
| sort @timestamp desc | limit 50
```

Take a `CorrelationId` and search `/parkops/dispatcher` for `correlation_id` to follow a
request across services. Many `409 Conflict` responses are normal (concurrent staff edits) and
do not alarm.

## 4. Restore the database

Backups: S3 `backup-bucket/sqlite/*.db.gz` nightly (02:15 UTC) and before every deploy, made by
the Go `parkops-ops` tool; daily EBS snapshots (7 days) are a second path.

```bash
cd /opt/parkops
OPS="sudo docker compose --project-directory /opt/parkops -f docker-compose.prod.yml --profile ops run --rm ops"
$OPS list-backups --bucket "$(cat backup-bucket)" | head
sudo docker compose -f docker-compose.prod.yml stop api
$OPS restore --bucket "$(cat backup-bucket)" --key sqlite/<timestamp>-<label>.db.gz
sudo docker compose -f docker-compose.prod.yml start api
```

`restore` refuses backups that fail `PRAGMA integrity_check` and keeps the replaced database
beside it as `parkops.db.replaced-<timestamp>`. On start-up the API applies any newer
migrations to the restored file. Reports filed after the backup are lost; search CloudWatch
for `New ... request` log lines to re-enter them.

## 5. Rotate the JWT signing key

Invalidates all staff sessions (they sign in again).

```bash
aws ssm put-parameter --name /parkops/prod/jwt-signing-key --type SecureString --overwrite --value "$(openssl rand -hex 32)"
```

Then re-run the latest Deploy (secrets are re-rendered on every deploy).

## 6. Submission abuse / spam

Per-IP limits return 429. For a sustained attack: tighten `RateLimiting__SubmitPerMinute` in
`api.env` via the deploy script, or block at the security group / add AWS WAF in front.
Supervisors can bulk-reject from the staff console.

## 7. Tableau dashboards stale

1. CloudWatch log group `/parkops/ops` shows each nightly run (02:45 UTC) and row counts.
2. Re-run manually: `$OPS export --bucket "$(cat /opt/parkops/reporting-bucket)"` (see §4 for `$OPS`).
3. Athena: `SELECT max(dt) FROM service_requests` in the reporting workgroup.
4. Tableau Cloud: check the extract refresh schedule (should be after 04:00 UTC).

## 8. Notifications not arriving

```bash
TOKEN=$(sudo grep NOTIFIER_INTERNAL_TOKEN /opt/parkops/notifier.env | cut -d= -f2)
sudo docker compose -f /opt/parkops/docker-compose.prod.yml exec api \
  curl -s -H "X-Internal-Token: $TOKEN" http://localhost:8080/internal/notifications/stats
```

| Observation | Cause | Action |
|---|---|---|
| `Pending` keeps growing, notifier `/healthz` 503 | Notifier can't reach the API or the token differs | `docker compose logs notifier`; redeploy so both env files are re-rendered from SSM |
| `Failed` rising, `MessageRejected` in logs | SES sandbox or unverified domain | Publish the `ses_dkim_records` output in DNS; request SES production access |
| `OptedOut` / `InvalidParameter` | Resident replied STOP or gave a bad number | Expected; these fail permanently and are not retried |
| Logs say `log sender, not delivered` | `notification_email_from` / `notification_sms_enabled` not set, or the host predates them | Set the Terraform variables; on an existing host write `/opt/parkops/notifier.settings` (see `user_data.sh.tftpl`) and redeploy |

Rotate the shared token like the JWT key (§5) using `notifier-internal-token`; the next deploy updates both services together.

## 9. Capacity and load testing

`services/ops/cmd/parkops-load` replays a storm-morning burst (fallen trees and trail damage
clustered around park hotspots, plus tracking lookups and park listings) at a fixed arrival rate:

```bash
cd services/ops
go run ./cmd/parkops-load --url http://localhost:8080 --rate 100 --duration 60s --p99 500ms
```

Baseline on a laptop (Release build, SQLite WAL, submission rate limit raised for the test):

| Rate | Errors | Submit p99 | Lookup p99 | Notes |
|---|---|---|---|---|
| 100 req/s | 0 | 9 ms | 2 ms | |
| 500 req/s | 0 | 1 ms | 1 ms | |
| 2,000 req/s | 0 | 304 ms | 59 ms | ~30% of reports merged as duplicates; <0.2% arrivals shed by the client cap |

A real storm morning is a few hundred reports an hour, so one host has more than 100× headroom.
The per-IP limit (10 submissions/min) is the binding constraint for a single client, by design.
Re-run before changing the data layer; CI runs a 20 s smoke version on every build.

The load test found that simultaneous reports of the same problem could race on the merged
request's concurrency stamp and reject a resident's report with 409. Submissions now retry from
a clean state; `Simultaneous_reports_of_the_same_issue_all_succeed_and_merge` guards it.

## 10. Escalation

Parks IT on-call → platform owner. Safety-critical backlog (open hazards past SLA) is visible in
the staff console KPI tiles and must be phoned to the Parks Operations duty supervisor.
