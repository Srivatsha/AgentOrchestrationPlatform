---
name: build-standard-test-users
description: Queue step 16 item 1 - a fixed set of 5 test tenants, 18-20 test users and 5 service accounts in OwnerTest, a new Operator persona, a shared FixedTestData helper, and migration of every test project off its private tenant/user creation.
---

# Build: Standard test users and fixed test tenants

## Tier & dependencies
- Queue step 16 item 1 (owner 2026-11-26, 2026-11-28, answers 2026-11-29). Item 2 (browser crash retry) is on feat/browser-crash-retry; item 3 (cleanup past guard triggers) merged as bb17a61c.
- Worktree C:\wt\stu, branch feat/standard-test-users. Do not touch C:\wt\qd, m21, mail, bcr or the main folder.
- Depends on (all Approved): identity/access, projects service, service accounts, audit.

## Source of truth
- Survey proposal (5 tenants, 18 users, FixedTestData, LockAsync, guard test, rollout) is summarised below; `tests/Shared/TestDatabase.cs` is the pattern for a linked shared file.
- `CLAUDE.md` rules "Fixed test tenants and users", "Callers", "Audit", "Migrations".

## Owner decisions (2026-11-29)
1. Add a real **Operator** persona (DbUp migration, additive, no triggers, number = next free when finished). Permissions, existing codes only: workflows.view, runs.view, runs.start, runs.cancel, queues.manage. Re-run (run again) and step details ride on runs.start / runs.view (builder verifies against code). Asset names: no read-only assets code exists today (only assets.manage, which also writes) - do NOT grant assets.manage; list the gap in the report. NOT granted: authoring, publish, promote, approvals, connections, users, personas, tenant settings, admin. Seeded like the other personas (looked up by name, role ids never hard-coded). Console Personas page and help page show it.
2. Test-only users, separate from the 8 demo users. Seeded by a test-only SQL (`tests/Shared/FixedTestData.sql`) run by the helper, never DbUp, never the dev seed.
3. Cross-process SQL app lock (sp_getapplock) serialises Test Settings and Test Isolation.
4. 5 fixed service accounts (no permission, inactive, lease only, revoke only, both); tests stop creating throwaway service accounts.
5. Start-of-run sweep deletes test-prefixed projects older than 1 hour in the three test tenants (via the merged cleanup approach from bb17a61c where guard triggers apply).
6. Lease tests and live browser/relational tests with their own scratch services: out of scope.

## Fixed data
Tenants: Dev Tenant (seed, ...111), Acme Corp (seed, ...112), Test Main 33333333-...-000000000001 (parallel, everyday), Test Settings ...02 (quotas, settings, persona/membership changes; serialized, reset at acquire and release), Test Isolation ...03 (kept empty; counts/paging/mass membership; serialized).
Users (ids 44444444-...-0000000000NN, max 20): Test Main: Admin, Project Owner, Maker, Maker Two, Checker, Checker Two, Maker+Checker, Admin+Approver, Viewer, No Access (member, no persona), Operator. Outsider (no tenant). Test Settings: Admin, Author, Approver, Viewer (plus Operator only if a mutation test needs one). Test Isolation: Admin, Author. Acme Corp: Acme Admin. Stay at or under 20.

## Deliverables
- [ ] Operator persona migration plus unit/integration test that it holds exactly the listed codes; seed tests still pass on any migrated DB; Console Personas page and help page updated.
- [ ] `tests/Shared/FixedTestData.cs` (constants, `EnsureAsync` idempotent MERGE from `FixedTestData.sql`, `LockAsync` app-lock scope that resets the mutable users and quota row, `UniqueName`, per-test scope that removes its own rows by id in finally, start-of-run sweep) linked into each test project like TestDatabase.cs.
- [ ] Migrate test projects in order: WebApiGateway (pilot), AgentCatalog, AgentRunner, then the rest (QueuesService, ProjectsService, ApprovalsHitl, LlmGateway, AssetsService, CredentialHosts, PlatformApi, WorkflowRegistry, IdentityAccess, CredentialBroker, EmailIntake, Artifacts, BrowserEngine, QueueConsumer, RelationalEngine, Shared). One commit per project. Old helpers become thin wrappers or are removed.
- [ ] Guard test last: fails on any tenant, user, role or service-account INSERT outside tests/Shared (and the allowed exemptions, listed in the test).
- [ ] Draft text (not edited in place): CLAUDE.md "Fixed test tenants and users" wording, platform-status and implementation-log entries, in the report.

## Definition of done
- [ ] Targeted suite per migrated project passes on AgentPlatformOwnerTest; no new tenants/users/service accounts appear in OwnerTest after a run (count before/after).
- [ ] Documentation convention on every touched file (header, doc comment on every method, Steps for logic). NLog only.
- [ ] Every real implementation touched is exercised by a real test.
- [ ] No test project references the shared dev DB; only OwnerTest used; no database created or dropped.

## Do not
- Never use AgentPlatformDev; never create/drop a database; ad hoc SQL read-only.
- Do not add a new permission code or give a service account a persona or a user a svc.* code.
- No triggers, no destructive migration. Do not edit docs/platform-status.md, implementation-log, CLAUDE.md or other .claude records.
- Do not run the full AgentRunner suite (the coordinator does at merge); check port 8843 is free before an AgentRunner class needing the test Broker. Ports 64xx only.
- Do not touch other open branches' worktrees.
