---
name: build-small-fixes-1
description: Tier 10 (owner, 2026-11-25) — three small independent fixes: IMAPS on the AP demo lab mail server, an SLA sweep that survives a bad approval row, and a cleanup script for test-generated data in AgentPlatformOwnerTest.
---

# Build: Small fixes 1

## Order and depth
- Owner, 2026-11-25: "start the small and tiny size chunks". Runs beside `build-destination-simplification` (no overlap). Backend Architect; builder Backend Dev (Sonnet); QA Engineer (Sonnet). Test database AgentPlatformOwnerTest only; never create or drop a database. Run only the tests you touch.

## Deliverables
1. **Lab mail server over TLS.** Email intake refuses plaintext IMAP; the lab's smtp4dev serves only plaintext 143 (port 6626). Give the demo lab IMAP over TLS (GreenMail with IMAPS, or smtp4dev behind a TLS port) with a lab certificate the Runner trusts in Development only (pinned SPKI as EmailIntake:Development already supports), on a 66xx port. Update `scripts/demo-lab-up.ps1`, the lab README, `docs/local-development.md` and the email intake help page with the exact connection values. Prove it with the email intake suite's live test against the lab, or a short documented manual check.
2. **SLA sweep robustness.** `SlaMonitorSweepService` stops the whole sweep when one approval row has an invalid assignee (for example `any`): `AssigneeRule.Parse` throws inside `EfApprovalTaskStore.GetBreachedUnescalatedPendingTasksAsync`. Skip and log (rate-limited, task id only) rows that cannot be read, escalate the rest, and add a test with one bad row among good ones.
3. **Test-data cleanup script.** `scripts/dev-cleanup-test-data.ps1`: AgentPlatformOwnerTest only (refuse any other database and any non-local instance). Deletes test-generated tenants and everything that belongs to them (users only in those tenants, memberships, projects, workflows, runs, approvals, queues, assets, connectors, audit rows only if the audit chain allows; otherwise leave audit alone and say so), and drops leftover private test schemas (`cf*`, `rs*` and other test schema patterns). Keeps the dev seed tenants (ids `11111111-1111-1111-1111-…`) and their data. Dry-run by default (prints counts), `-Apply` to delete, in batches, in dependency order. Documented in `docs/local-development.md`.

## Do not
- Do not touch AgentPlatformDev or the owner's services and ports (5000, 5173-5180, 8443).
- Do not change production behaviour beyond deliverable 2.
