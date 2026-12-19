# ParkOps — City Park Maintenance Tracker

[![CI](https://github.com/mahitCherkui/City-Park-Maintenance-Tracker-/actions/workflows/ci.yml/badge.svg)](https://github.com/mahitCherkui/City-Park-Maintenance-Tracker-/actions/workflows/ci.yml)
[![Deploy](https://github.com/mahitCherkui/City-Park-Maintenance-Tracker-/actions/workflows/deploy.yml/badge.svg)](https://github.com/mahitCherkui/City-Park-Maintenance-Tracker-/actions/workflows/deploy.yml)

A city parks department gets hundreds of reports a week: broken swings, fallen trees, dead
lights, graffiti. They arrive by phone and email, the same problem gets reported ten times,
safety hazards sit behind litter in the queue, and crews drive back and forth across town.

**ParkOps** turns that into a managed pipeline:

- **Residents** drop a pin on a map, describe the problem and get a tracking code.
- The **API** geofences the report to a park, **merges duplicates** within 75 m, scores
  **priority** (severity, safety, corroboration, age) and sets a category-specific **SLA**.
- **Supervisors** triage a prioritized queue and assign crews that are equipped for the job.
- A **Go dispatcher** plans each crew's day: priority-weighted insertion + 2-opt + relocate,
  fitting work into the shift and protecting SLA-critical jobs.
- A **background SLA monitor** flags breaches and re-scores ageing work.
- **Preventive maintenance schedules** (inspections, irrigation walks, deep cleans) generate work
  orders automatically, without stacking duplicates.
- **Crew suggestions** rank qualified crews by proximity, spare capacity and nearby work.
- An **asset registry** links each report to the light, play structure or restroom that failed,
  so supervisors (and Tableau) can see repeat failures and decide whether to repair or replace.
- **Resident notifications**: anyone who leaves an email or phone number (including people whose
  report was merged as a duplicate) gets a receipt and updates by email or SMS, delivered by a Go
  service from a transactional outbox.
- **DBSCAN hotspot analysis** finds chronic problem areas for capital planning.
- **Tableau** dashboards report backlog, SLA compliance and crew throughput from a PII-free
  reporting lake (S3 → Glue → Athena).
- Everything ships through **GitHub Actions** to **AWS EC2** provisioned by **Terraform**,
  with health-gated deploys and automatic rollback.

| | |
|---|---|
| ![Staff console](docs/images/staff-console.jpg) | ![Crew route](docs/images/crew-route.jpg) |

## Architecture

```mermaid
flowchart LR
  R[Resident browser] -->|HTTPS| C
  S[Staff console] -->|HTTPS + JWT| C
  subgraph EC2["AWS EC2 (Docker Compose)"]
    C[Caddy<br/>TLS, headers] --> A[ParkOps API<br/>ASP.NET Core 10]
    A -->|EF Core| D[(SQLite WAL<br/>/opt/parkops/data)]
    A -->|HTTP + resilience| G[Dispatcher<br/>Go: routing + DBSCAN]
    A -.-> M[SLA monitor<br/>BackgroundService]
    N[Notifier<br/>Go: outbox delivery] -->|claim / ack| A
  end
  N -->|email| SES[Amazon SES]
  N -->|SMS| SNS[Amazon SNS]
  D -->|parkops-ops backup| B[(S3 backups)]
  D -->|parkops-ops export| L[(S3 reporting lake)]
  L --> GL[Glue catalog] --> AT[Athena] --> T[Tableau]
  GH[GitHub Actions] -->|OIDC| ECR[(ECR)]
  GH -->|SSM Run Command| EC2
  EC2 --> CW[CloudWatch logs, alarms, dashboard]
```

More detail in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Tech stack

| Area | Choice |
|---|---|
| API | C#, ASP.NET Core 10 minimal APIs, EF Core 10 + SQLite (WAL) with migrations, background workers (SLA monitor, preventive maintenance), JWT auth, rate limiting, ProblemDetails, OpenAPI |
| Optimization service | Go 1.27 standard library only: priority-insertion + 2-opt/relocate VRP heuristic, grid-indexed DBSCAN, Prometheus metrics |
| Notifications | Transactional outbox in C# + Go notifier: lease-based claiming, retries with backoff, SES email / SNS SMS, AWS SDK for Go v2 |
| Ops tooling | Go CLI `parkops-ops`: pure-Go SQLite snapshots, verified backups/restores, Tableau exports, AWS SDK for Go v2 |
| Resilience | `Microsoft.Extensions.Http.Resilience` (timeouts, retries with jitter, circuit breaker) + local greedy fallback planner |
| Web UI | Resident page and crew work queue in vanilla HTML/JS + Leaflet; supervisor operations dashboard in **Blazor WebAssembly** (C#), all served by the API |
| Containers | Multi-stage Dockerfiles, non-root .NET image, distroless Go image, Caddy edge |
| Infrastructure | Terraform: VPC, EC2 (IMDSv2, SSM-only), EIP, ECR, S3, IAM, GitHub OIDC, DLM snapshots, CloudWatch, Route 53 health check, Glue, Athena |
| CI/CD | GitHub Actions: tests, vuln audits (NuGet, govulncheck, Trivy), Terraform validate, compose smoke test, OIDC deploy via SSM with health-gated rollback |
| Reporting | Tableau via Amazon Athena connector over partitioned JSON snapshots |

## Run it locally

**Docker (everything):**

```bash
docker compose up --build
```

Then open <http://localhost:8080> (resident page), <http://localhost:8080/staff.html>
(work queue) and <http://localhost:8080/ops/> (supervisor dashboard). Dev accounts are
`supervisor` / `tech`, password in `docker-compose.yml`; one sign-in covers both staff apps.

**Without Docker** (needs .NET 10 SDK and Go 1.23+):

```bash
cd services/dispatcher && go run ./cmd/dispatcher          # :8081
```

```bash
cd src/ParkOps.Api && ASPNETCORE_ENVIRONMENT=Development dotnet run --urls http://localhost:5080
```

```bash
./scripts/smoke-test.sh http://localhost:5080
```

[`src/ParkOps.Api/ParkOps.Api.http`](src/ParkOps.Api/ParkOps.Api.http) has ready-made requests,
and the OpenAPI document is at `/openapi/v1.json`.

## API at a glance

| Method | Path | Who | Purpose |
|---|---|---|---|
| POST | `/api/requests` | public (rate limited) | Report an issue; merges duplicates |
| GET | `/api/requests/{code}` | public | Track status and timeline (no PII) |
| GET | `/api/parks`, `/api/categories` | public | Reference data |
| POST | `/api/auth/token` | staff | Exchange credentials for a JWT |
| GET | `/api/staff/requests` | staff | Prioritized, filterable work queue |
| POST | `/api/staff/requests/{id}/status` | staff | Lifecycle transitions (optimistic concurrency) |
| GET | `/api/staff/requests/{id}/crew-suggestions` | supervisor | Qualified crews ranked by distance, load, synergy |
| POST | `/api/staff/requests/{id}/assign` | supervisor | Assign a qualified crew |
| GET | `/api/staff/requests/{id}/history` | staff | Audit trail |
| GET | `/api/staff/crews/{id}/route` | crew / supervisor | Optimized day plan (Go), with fallback |
| GET | `/api/staff/analytics/summary` | supervisor | Backlog, SLA compliance, time to resolve |
| GET | `/api/staff/analytics/hotspots` | supervisor | DBSCAN clusters |
| GET/POST | `/api/staff/schedules` | supervisor | Preventive maintenance schedules (`/generate` runs now) |
| GET | `/api/staff/assets` | staff | Asset registry with reliability metrics (`?replacementOnly=true`) |
| POST | `/api/staff/assets`, `/{id}/retire` | supervisor | Register or retire an asset |
| POST | `/api/staff/requests/{id}/asset` | staff | Link a request to the asset it is about |
| GET | `/api/staff/notifications/health` | supervisor | Notification delivery health (recipients masked) |
| GET | `/health/live`, `/health/ready` | ops | Liveness / readiness (DB + dispatcher) |

## Testing

```bash
dotnet test                                   # 78 unit + integration tests
cd services/dispatcher && go test -race ./... # routing, clustering, HTTP, metrics
cd services/ops && go test -race ./...        # backups, restores, exports vs. the real EF schema
cd services/notifier && go test -race ./...   # templates, senders, retry/dedup worker
go test -bench . ./internal/...               # optimizer and DBSCAN benchmarks
```

Integration tests boot the real API with `WebApplicationFactory`, a throwaway SQLite file, a
fake business clock (to fast-forward SLAs) and the dispatcher deliberately offline to prove the
fallback path.

## Deploying

1. `cd infra/terraform && terraform init -backend-config=backend.hcl && terraform apply`
2. Set GitHub repository variables from the Terraform outputs: `AWS_REGION`,
   `AWS_DEPLOY_ROLE_ARN`, `ECR_REGISTRY`, `EC2_INSTANCE_ID`, `PUBLIC_URL`.
3. Create a `production` environment in GitHub (optionally with required reviewers).
4. Merge to `main`. The pipeline tests, builds immutable images tagged with the commit SHA,
   ships them through SSM, waits for `/health/ready` and rolls back automatically if it fails.

Operations: [docs/RUNBOOK.md](docs/RUNBOOK.md) · Reporting: [docs/TABLEAU.md](docs/TABLEAU.md) ·
What's next: [docs/ROADMAP.md](docs/ROADMAP.md)

## Repository layout

```
src/ParkOps.Api/          ASP.NET Core API, EF Core model, resident page and work queue (wwwroot)
src/ParkOps.Ops/          Blazor WebAssembly supervisor dashboard, hosted by the API at /ops/
tests/ParkOps.Api.Tests/  xUnit unit + integration tests
services/dispatcher/      Go route optimizer and hotspot service
services/ops/             Go CLI: backups, restores, Tableau exports
services/notifier/        Go service: delivers resident email/SMS from the outbox
deploy/                   Compose (prod), Caddyfile, deploy script
infra/terraform/          AWS infrastructure
reporting/                Athena views for Tableau
scripts/                  Smoke test
docs/                     Architecture, runbook, Tableau guide, roadmap
```
