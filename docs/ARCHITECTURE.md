# Architecture

## Goals and constraints

- A mid-sized city: ~50 parks, a few hundred reports a week, 5–15 crews. Peak load is a storm
  morning, not millions of users.
- Small IT budget and team: one EC2 host, no Kubernetes, no managed database bill, nothing that
  needs a dedicated operator.
- Public-facing intake must survive abuse; staff data and resident contact details must be protected.
- Crews must always get a work list, even if the optimizer is down.

## Components

| Component | Responsibility | Why this shape |
|---|---|---|
| **ParkOps API** (C#/.NET 10) | Intake, geofencing, duplicate merge, priority/SLA, workflow, auth, analytics, UI hosting | One deployable for all transactional logic keeps consistency simple |
| **Operations dashboard** (Blazor WebAssembly) | Supervisor view: SLA overview, preventive schedules, notification health | Runs in the browser and calls the same staff API as every other client, so it adds no server-side state; static files hosted by the API |
| **Dispatcher** (Go) | Crew route optimization, DBSCAN hotspots | CPU-bound, stateless, independently scalable; Go gives tight loops and a 10 MB distroless image |
| **SQLite (WAL)** | System of record | Single-writer workload of this size fits comfortably; zero ops; online `.backup` + EBS snapshots |
| **Caddy** | TLS (ACME), security headers, compression, hides internal routes | Automatic certificates without a load balancer |
| **SLA monitor** | Breach detection and re-prioritization every 5 min | In-process `BackgroundService` avoids a second scheduler |
| **Asset registry** (C#) | Links reports to the nearest matching asset (30 m, kind-aware); computes failures, mean days between failures and replacement flags | Turns individual complaints into maintenance history without extra work for residents or crews |
| **Preventive maintenance worker** | Hourly: turns due schedules into work orders | Recurring work flows through the same queue, routing and SLA tracking |
| **Notification outbox** (C#) | Writes resident messages in the same transaction as the status change; serves a lease-based claim/ack API on the private network | No lost or phantom notifications; delivery can fail without blocking staff |
| **Notifier** (Go) | Claims, renders and sends via SES/SNS, reports results | Small static service; retries, de-duplication and provider error handling isolated from the API |
| **parkops-ops** (Go CLI) | Verified backups/restores, Tableau exports | Static binary run from cron/deploy; tested against the schema generated from EF migrations |
| **Reporting lake** | Nightly PII-free snapshots → S3 → Glue → Athena → Tableau | Analytics load never touches the live DB |

## Request lifecycle

```mermaid
stateDiagram-v2
  [*] --> Submitted
  Submitted --> Triaged
  Submitted --> Assigned
  Submitted --> Rejected: supervisor
  Submitted --> Duplicate
  Triaged --> Assigned
  Triaged --> Rejected: supervisor
  Triaged --> Duplicate
  Assigned --> InProgress
  Assigned --> Triaged: unassign
  Assigned --> Resolved
  InProgress --> Resolved: note required
  InProgress --> Assigned
  Resolved --> Closed
  Resolved --> InProgress: reopen (supervisor)
  Rejected --> Triaged: supervisor
  Closed --> [*]
  Duplicate --> [*]
```

Every transition appends a `RequestEvent` (actor, from, to, note, time): a complete audit trail.
Writes use an optimistic concurrency stamp, so two supervisors editing the same request get a
409 instead of silently overwriting each other.

## Key algorithms

### Duplicate detection
Same category, open, created within 14 days, within 75 m. An indexed bounding-box query on
`(Category, Status, Latitude, Longitude)` narrows candidates, then exact haversine picks the
nearest. A merge increments `ReportCount` (raising priority with diminishing returns) and, if
the new reporter flags a hazard, tightens but never loosens the SLA.

### Priority score (0–100)
`severity(category) + 25·hazard + min(20, 6·log2(reports)) + min(10, age_days) + 15·breached`
(or +8 in the last 20% of the SLA window). Recomputed by the SLA monitor so ageing work rises.

### Crew routing (Go)
A prize-collecting VRP variant for one vehicle with a time budget:
1. **Priority-ordered cheapest insertion**: high-priority jobs claim shift capacity first;
   jobs that cannot fit are dropped (deferred).
2. **Local search**: 2-opt segment reversal + single-stop relocation until no improving move.
3. **Re-insertion** of deferred jobs into time freed by local search.

Objective: travel minutes + lateness·4·(1 + priority/25) + a small completion-time term that
pulls high-priority work earlier. Bounded at 300 stops and a 3 s budget per request.
If the service is unreachable, the API's resilience pipeline fails fast and a local greedy
planner produces a usable route (`source: "fallback"`).

### Hotspots (Go)
DBSCAN on a uniform grid of ε-sized cells (neighbour search touches only 3×3 cells, so
roughly O(n) for realistic data). Points are weighted by report count and priority; clusters
are ranked by total weight.

## Security

- Staff auth: JWT (HMAC-SHA256, 10 h), signing key from SSM Parameter Store; PBKDF2 password
  hashes via ASP.NET Core Identity's hasher with constant-time-ish failure path; role policies
  (`Staff`, `Supervisor`) and crew scoping on routes.
- Abuse controls: per-IP sliding-window limit on submissions, fixed-window limit on login,
  request size limits, strict input validation, ProblemDetails errors without stack traces.
- PII: reporter contact is only visible to staff, never in public responses or reporting exports.
- Network: only 80/443 open; administration via SSM Session Manager (no SSH); IMDSv2 required;
  dispatcher is not routable from the edge.
- Supply chain: NuGet audit with transitive pins, govulncheck, Trivy image scan, SRI on CDN assets,
  immutable ECR tags, GitHub OIDC (no long-lived AWS keys).

## Observability

- Structured JSON logs from both services with a shared `X-Correlation-ID`, shipped to CloudWatch.
- Log metric filters → alarms for API errors and edge 5xx; EC2 auto-recover/reboot alarms;
  Route 53 health check on `/health/ready`; a CloudWatch dashboard.
- Dispatcher exposes Prometheus metrics (`/metrics`, internal only).

## Scaling path

The current design is sized for one city on one host. When that stops being true:
1. Move SQLite → **RDS PostgreSQL** (EF Core provider swap + migrations) and run the API behind
   an ALB on two or more instances (or ECS Fargate).
2. Move the SLA monitor to a single-leader worker (or EventBridge Scheduler + Lambda).
3. Run the dispatcher as its own autoscaled service; it is already stateless.
4. Swap the nightly export for change-data-capture into the lake.

## Notification delivery

```mermaid
sequenceDiagram
  participant S as Staff console
  participant A as API (C#)
  participant DB as SQLite
  participant N as Notifier (Go)
  participant P as SES / SNS
  S->>A: POST /status (Resolved)
  A->>DB: one transaction: status + event + outbox rows (one per subscriber)
  loop every 5 s (immediately when a batch is full)
    N->>A: POST /internal/notifications/claim
    A->>DB: mark Sending, lease 120 s, attempts+1
    A-->>N: messages
    N->>P: send rendered email / SMS
    N->>A: POST /{id}/result (success | transient | permanent)
  end
```

- **At-least-once.** A crash between send and ack leaves the lease to expire and the message to be
  re-claimed. The notifier remembers recently sent ids and re-acks instead of sending twice.
- **Retries.** Transient failures back off 30 s × 2ⁿ (capped at 1 h) for up to 6 attempts. Rejected
  addresses, opted-out numbers and unknown templates fail permanently straight away.
- **Privacy.** Payloads carry only the tracking code, category, park, status and (for "resolved") the
  resolution summary. Logs mask recipients. SES suppresses bounced and complaining addresses.
- **Security.** `/internal/*` needs a 48-character token from SSM (compared in constant time), is
  excluded from OpenAPI and returns 404 at the Caddy edge.
