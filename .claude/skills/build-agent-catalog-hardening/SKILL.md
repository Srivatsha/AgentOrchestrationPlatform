---
name: build-agent-catalog-hardening
description: Tier 10 — closes the agent catalog's maker-checker gaps (tool publish by a second person, publish of exactly what was reviewed) and two test-infrastructure follow-ups.
---

# Build: Agent Catalog Hardening

## Tier & dependencies
- Tier: 10
- Depends on: `build-agent-catalog`
- Blocks: `build-agent-invoke`, `build-library-console`. Both must build on the hardened publish contract.

## Source of truth
- The `build-agent-catalog` ledger row, gaps E1 and E2 (security reviewer Ghost Rider, Architect Kitty Pryde)
- `planning/component-technical-specification.md` §21, plus the proposed §21 corrections in that row
- Owner decision 2026-11-08: merge the catalog, and fix these as follow-ups

## Deliverables
- [ ] **E1, tool maker-checker:** a new `tools.publish` permission, seeded for Admin, Project Owner and Approver. Tool publish requires it, not `tools.manage`.
  - The author of a tool version whose declared side effect is not ReadOnly, or that has a credential scope, cannot publish it.
  - The check is repeated inside the publish transaction under a lock, the same as for agent publish.
  - Agent publish is also refused when the publisher authored any pinned tool version that writes or has a credential scope.
- [ ] **E2, publish what was reviewed:** both publish routes take the version's row version, or a content hash, as an `If-Match` header (or body field). A mismatch returns 409 and changes nothing. The Gateway contract and §21 signatures are updated.
- [ ] **Tool identity frozen per version:** what the model sees for a pinned tool version (name and description) is captured on `ToolVersions` at publish, so later edits to `agents.Tools` cannot change a published version. Use a migration if needed.
- [ ] **IdentityAccess tests:** `PersonaSeedDataIntegrationTests` look up role IDs by name, so they pass on any database.
- [ ] **Gateway test database:** the database for `tests/AgentPlatform.WebApiGateway.Tests/Integration/TestSupport.cs` (and the other test projects' `TestSupport`) comes from an environment variable. It defaults to `AgentPlatformDev` only when the variable is unset, and `CLAUDE.md`'s isolation recipe is updated to use the variable instead of the find-and-replace overlay.
- [ ] **Spec and docs:** write the proposed §21 corrections into the spec, and update `docs/platform-status.md` and `docs/implementation-log.md`.

## Definition of done
- [ ] **Self-publish refused:** a real-database test proves an Admin who authored a writing tool cannot publish it, and cannot publish an agent pinning it. A different Approver can do both.
- [ ] **Stale publish refused:** a test proves a publish with a stale row version or hash returns 409 and leaves the draft unpublished.
- [ ] **Frozen identity:** a test proves editing a tool's name after publish leaves the published version's captured name unchanged.
- [ ] **IdentityAccess:** the suite passes 30 of 30 on an isolated database.
- [ ] **Full backend suite** passes, run through the new environment variable, with no overlay.

## Do not
- Do not loosen any existing catalog rule.
- Do not let a client-supplied version or hash bypass the server's own lock.
