---
name: build-platform-audit
description: Tier 10 — moves every security-sensitive action in the platform onto the shared audit component built in build-connector-credentials (append-only, tamper-evident, caller identity, IP and machine name), so one audit trail answers who did what, from where.
---

# Build: Platform-Wide Audit

## Order and depth
- **Order:** after `build-connector-credentials`, which builds the shared audit component (`src/Audit`, `IAuditWriter`, `audit.AuditEvents`, caller-context capture, hash chain, Admin read API, `docs/audit.md`).
- Security depth: **threat note**. Run by the **Security Architect**. Builders: **Backend Dev** (and **UI Dev** only if a Console view is added). **Security Engineer** and **QA Engineer**. At most two revision cycles.

## Source of truth: owner decision, 2026-11-18
"Make sure extensive audit logs are written. Capture the caller, called IP, machine name, caller identity and other additional fields", then "apply platformwide". NLog and OpenTelemetry stay as operational telemetry; they are not the audit trail (logs rotate, traces are sampled, neither is tamper-evident, and by rule they omit identifying ids).

## Current state (verify at pre-start)
- `security.CredentialAuditLog` (thin), `artifacts.ArtifactAccessLog` (append-only), `registry.PromotionHistory`, `execution.RunHistory`; other actions are only in logs and traces.
- The shared audit component from `build-connector-credentials`, used today by the credential paths only.

## Deliverables
1. **Audit every security-sensitive action through `IAuditWriter`**, granted and denied alike, with the common fields (time, outcome and reason, trace id, tenant, project, caller principal type and id, persona at the time for users, remote IP with trusted-proxy handling, reported host for service callers, user agent, the called service's machine, process and version) plus event-specific attributes from an allow-list:
   - sign-in and sign-out, token refresh failures, tenant switch;
   - users, personas and persona assignments; project create, archive and membership changes (including the last-owner guard refusals);
   - workflow create, delete, save version, promotion request and decision, rollback, trigger changes;
   - agents, tools, connectors, connections and node types: create, publish (maker and checker), archive, unarchive, promote to tenant;
   - approvals: assignment, decision, reassignment, escalation;
   - runs: start, cancel, run again, manual re-queue;
   - assets: create, update, delete, secret reads; artifact downloads (fold `ArtifactAccessLog` in or bridge it);
   - LLM provider keys: set, replace, delete (never the value); model routing changes; secret-health views;
   - every 401/403 on user and service routes (rate-limited aggregation is allowed, per the threat note).
2. **Existing tables:** bridge or migrate `CredentialAuditLog`, `ArtifactAccessLog` and `PromotionHistory` without breaking readers; document the choice.
3. **Read access:** the Admin audit API filters by category, action, principal, project, outcome and time; CSV export for Admins (audited itself).
   - **Field visibility (owner decision CC-F08, 2026-11-19):** tenant Admins see caller identity, caller IP and user agent (and the reported caller host for service callers), but **not** our own machine name, process, service version or internal endpoint details. Those stay in the store for platform operators only (a separate operator-level read, not a tenant persona). The API, the CSV export and any audit viewer screen apply this; a test proves a tenant Admin's response and export never contain them.
4. **Architecture test:** every controller action or service method marked security-sensitive calls `IAuditWriter` (for example by an attribute plus a test that scans for it), so a new action cannot skip the audit.

## Definition of done
- Each listed action writes one audit record with the expected fields, for success and refusal, covered by tests.
- The no-secrets scan, append-only permissions and hash-chain verification pass on the new events.
- The full AgentRunner suite plus every touched suite pass; Console checks if the Console changes.
- `docs/audit.md` lists every event type; status docs and help updated.

## Isolation
- Branch `feat/platform-audit`, worktree `C:\wt\audit`, own scratch database, side ports. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Owner tests on side ports against `AgentPlatformOwnerTest`.
