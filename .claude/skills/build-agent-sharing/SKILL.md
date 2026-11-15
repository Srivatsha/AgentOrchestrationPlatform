---
name: build-agent-sharing
description: Tier 10 — agents and tools follow project membership, with opt-in sharing to the tenant, and an agent always runs with the credentials, assets and LLM key of the project that runs it.
---

# Build: Agent Sharing and Project Membership for the Catalog

## Tier & dependencies
- Security depth: **full threat model** (credential and key scope, project isolation).
- Tier: 10
- Depends on: `build-admin-users` (merged `55284b5`), `build-agent-tool-calling` (merged `a1894c8`), `build-agent-catalog`, `build-agent-invoke`
- Changes authorization and credential scope: Architect on Opus; `security-agent` and `qa-test-engineer-agent` mandatory, with re-review of every blocking fix.
- Should land before or alongside `build-library-console` (Agent Hub), whose screens show the sharing setting. If Agent Hub runs first, it shows sharing read-only and this chunk adds the editor.

## Source of truth: owner decision, 2026-11-13 (security reviewer Sentinel-Admin's recommendation, accepted)
1. **Resolution always happens in the running project (the essential rule).** Credentials, assets, bindings and the LLM provider key always resolve in the project of the run that pinned the agent, never the agent's owning project. This closes the cross-project credential gap even before the rest is built.
2. **Sharing is opt-in.** An agent has a sharing setting, `Project` (default) or `Tenant`, that only the owning project's owner or a tenant Admin can change. It is checked at draft save, at publish, at pin (workflow save and promotion) and again at run start.
3. **Pinning needs read access:** membership in the agent's owning project, or a version shared to the tenant.
4. **Catalog reads and writes follow membership:** agent and tool routes (list, read, draft, publish, archive) are gated by `IProjectAccessPolicy` like every other project resource; agent prompts and tool settings are no longer readable tenant-wide unless shared.
5. **Audit:** each run step records the agent's owning project and the run's project.

## Current state (on master after `55284b5`)
- `agents.Agents` and `agents.Tools` carry a project; catalog routes check `agents.*`/`tools.*` personas only, not membership.
- Cross-project pins are allowed (§21, amended in `a1894c8`).
- `IProjectAccessPolicy` (ProjectsService) is the single membership check; don't write a second one.

## Deliverables
- [ ] Sharing column(s) and migration (next free number), defaulting existing agents to `Project` scope, unless that would break an existing cross-project pin. In that case default those agents to `Tenant` and list them in the report.
- [ ] Rule 1 enforced and tested: credential leases, asset bindings and the LLM key for an `agent.invoke` step use the run's project.
- [ ] Rules 2–4 enforced on the server, with the same-404 behaviour; promotion gate issue `AGENT_NOT_SHARED`.
- [ ] Run step records both project ids; the step drawer shows "Agent from project X".
- [ ] Spec §21 amended.

## Definition of done
- Real-database tests for:
  - a project B author cannot read, pin or run project A's unshared agent;
  - a tenant-shared version can be pinned and runs with B's credentials and key;
  - changing sharing needs owner or Admin;
  - a run started before a share was revoked keeps its pinned behaviour per the rule recorded in §21 (decide and document);
  - every catalog route family respects membership.
- A replay test for the run-start check.
- Full suites pass. Security and QA sign-off, with re-reviews.

## Isolation
- Branch `feat/agent-sharing` from `master`, worktree `C:\wt\share`, database `AgentPlatformShare`, ports 90xx. Follow `CLAUDE.md`. Specialists in the foreground, one at a time.
