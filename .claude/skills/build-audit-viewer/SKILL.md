---
name: build-audit-viewer
description: Tier 9 — read-only audit views: credential decisions and session recording records, by run and across the tenant.
---

# Build: Audit Viewer

## Tier & dependencies
- Tier: 9
- Depends on: `build-permission-enforcement`, `build-credential-broker`, `build-agent-runtime`
- Blocks: nothing currently planned

## Source of truth
- `planning/data-model-specification.md` §4.5
- `planning/component-technical-specification.md` §§6, 11, and 23

## Deliverables
- [ ] New `audit.view` permission, seeded for Admin
- [ ] Read-only, paged APIs over `security.CredentialAuditLog` and `security.SessionRecordingIndex`
- [ ] Audit page with filters for run, decision, target, and date
- [ ] Run detail links to its audit records
- [ ] Decide and document how recording content is accessed; list records only if no safe content path exists

## Definition of done
- [ ] Tenant scoping is tested through the run join, since these tables have no `TenantId`
- [ ] No response contains a credential value, and a test checks this
- [ ] Component tests mock client interfaces; full test suites pass

## Do not
- Do not add a write path to these tables
- Do not give the Gateway a network path to the execution plane
- Do not expose a recording's raw storage path to the browser
