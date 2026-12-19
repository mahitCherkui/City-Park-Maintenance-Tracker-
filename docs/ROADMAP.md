# Roadmap

Ideas ranked by value to the parks department. Checked items are done.

## Done
- [x] Resident intake with geofencing, duplicate merging, priority and SLA
- [x] Staff workflow with audit trail, roles, optimistic concurrency
- [x] Go route optimizer and DBSCAN hotspots, with fallback planner
- [x] Background SLA monitor
- [x] Web UI for residents and staff
- [x] Docker, Terraform (EC2/ECR/S3/IAM/OIDC/CloudWatch), CI/CD with rollback
- [x] Tableau reporting lake (S3 → Glue → Athena)
- [x] Crew auto-suggest ranked by proximity, spare capacity and route synergy
- [x] EF Core migrations with baselining and CI drift check
- [x] Preventive maintenance schedules
- [x] Go ops CLI replacing Bash backup/export scripts
- [x] Resident notifications (C# outbox + Go notifier, SES/SNS)
- [x] Blazor WebAssembly operations dashboard for supervisors
- [x] Asset registry with auto-linking, failure history and repair-vs-replace flags
- [x] Storm-morning load test (Go `parkops-load`) with CI thresholds

## Next
- [ ] Photo attachments on reports (pre-signed S3 uploads, image size limits, EXIF stripping)
- [ ] OpenTelemetry traces across API → dispatcher
- [ ] Postgres + ALB + second instance for high availability (see ARCHITECTURE scaling path)
- [ ] Accessibility audit (WCAG 2.2 AA) and Spanish translation of the resident page
