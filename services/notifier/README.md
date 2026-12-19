# notifier

Go service that delivers resident notifications from the API's transactional outbox.

```
claim (lease) ──► render template ──► SES (email) / SNS (SMS) ──► report result
```

| Variable | Default | Meaning |
|---|---|---|
| `NOTIFIER_INTERNAL_TOKEN` | required | Shared secret for `/internal/notifications/*` (16+ chars) |
| `PARKOPS_API_URL` | `http://api:8080` | API on the private network |
| `NOTIFIER_SENDER` | `log` | `log` (prints masked messages, sends nothing) or `aws` |
| `NOTIFIER_EMAIL_FROM` | | SES sender; enables email when `NOTIFIER_SENDER=aws` |
| `NOTIFIER_SES_CONFIGURATION_SET` | | SES configuration set (bounce/complaint suppression) |
| `NOTIFIER_SMS_ENABLED` | | `true` enables SMS via SNS |
| `PUBLIC_BASE_URL` | `http://localhost:8080` | Base for tracking links in messages |
| `NOTIFIER_TIMEZONE` | `America/Denver` | Time zone for deadlines shown to residents |
| `NOTIFIER_POLL_SECONDS` / `NOTIFIER_BATCH` / `NOTIFIER_CONCURRENCY` | 5 / 20 / 4 | Polling and parallelism |

`GET /healthz` returns 503 if the API hasn't been reached recently; `GET /metrics` exposes
`parkops_notifier_{sent,failed,deduplicated,poll_errors,report_errors}_total`.

Run locally against `dotnet run` (API started with `Notifications__InternalToken` set to the same value):

```bash
NOTIFIER_INTERNAL_TOKEN=local-dev-token-0123456789 PARKOPS_API_URL=http://localhost:5080 go run ./cmd/notifier
```
