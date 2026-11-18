---
name: build-library-console
description: Tier 10 — the Console's Agent Hub (formerly Library): agents, tools, connectors, and node types, plus the Studio agent picker.
---

# Build: Agent Hub (Console)

**Name (owner, 2026-11-12):** the section is called **Agent Hub**, not "Library" or "Marketplace". Nav: Build > Agent Hub, route `/agent-hub`. The chunk id stays `build-library-console`.

## Tier & dependencies
- Tier: 10
- Depends on: `build-agent-catalog`, `build-agent-invoke`, `build-console-ui`, `build-agent-studio-ui`, `build-agent-catalog-hardening`
- Blocks: nothing currently planned

## Source of truth
- `planning/component-technical-specification.md` §21's Console section

## Owner decisions folded in (2026-11-13, from build-agent-tool-calling)
- **Tool archive:** only Admin and Project Owner may archive a tool, and there is an **unarchive** (restores the tool; agents pinning it work again). Server-side permission and tests, not only hidden buttons.
- **Studio caps block:** don't call `GET /api/v1/agents/settings` for callers who aren't tenant administrators (no 403 noise); show the version's caps only.
- **Refused tool calls count toward the caps** (malformed, unknown and refused calls each use one call), so a model cannot loop on refused calls up to MaxIterations.

## Current state (on master `d8c06e9`)
- No Agent Hub section or `/agent-hub` route yet. The Console has `src/shared/api/IAgentCatalogClient.ts` and `HttpAgentCatalogClient.ts` (used by the Studio agent step picker, Published-only versions).
- Server: `AgentsController` and `ToolsController` in `src/WebApiGateway/AgentPlatform.WebApiGateway.Api/Controllers`, hosted by the Platform API (`src/PlatformApi/AgentPlatform.PlatformApi`, port 5000). Every route declares a principal kind and a permission; the route-enumeration test (`tests/AgentPlatform.WebApiGateway.Tests/Integration/PlatformRouteEnumerationTests.cs`) fails on any new route that doesn't. Permissions `agents.*` and `tools.*`; tool publish is maker-checker (`tools.publish`, migration 0034). `POST /api/v1/tools/{toolId}/archive` exists, open to `tools.manage`, irreversible.
- Tool-call caps live in the Agent Harness/Runner (`maxToolCallsPerResponse`, `maxToolCallsPerNode`, tenant maximum via `GET`/`PUT /api/v1/agents/settings`, migration 0038). Refused calls currently do not count.
- Agents and tools are not yet membership-gated or shareable: that is `build-agent-sharing`, which runs after this chunk. Show each item's owning project; leave sharing out (no placeholder control).
- Design system: `PageHeader`, `Tabs` (with `urlParam`), `Toolbar`, `EmptyState`, `ReadOnlyNote`, `data-table`, `ConfirmDialog` with danger tone; hide actions the user cannot perform (`usePermissions`), the server re-checks.

## Deliverables
- [ ] Agent Hub section with Agents, Tools, Connectors, and Node types tabs
- [ ] Agent editor: instructions, model alias, tools, limits, version history, diff, and publish
- [ ] Tool editor: connector, input schema, side effect, and credential scope name
- [ ] Each item shows owner, version, status, and where it is used
- [ ] Studio picker for agent and version, with a notice when a newer version is published

## Definition of done
- [ ] Component tests mock client interfaces and cover loading, empty, error, and 403 states
- [ ] A browser test creates a tool and agent, publishes them, and pins them in a workflow
- [ ] No page shows a credential value
- [ ] `npm run build` and the full Console test suite pass

## Do not
- Do not ship tabs for capabilities with no runtime, such as knowledge bundles
- Do not call a real connector or LLM from Studio's simulator

## Process
- Security-relevant (new permission rule for archive/unarchive, cap counting in the Runner): `security-agent` review mandatory, `qa-test-engineer-agent` for the cap-counting tests. Re-review every blocking fix.
- Help pages: add `frontend/console/src/features/help/content/agent-hub.md` and link it from the page header.

## Isolation
- Runs in parallel with `build-opentelemetry`. Don't edit Observability, LLM Gateway telemetry or provider-key files, or host `Program.cs` files. If you must touch one, stop and report.
- Take the next free migration number when you finish (last on master: `0041`); OpenTelemetry may also add one.
- Branch `feat/agent-hub` from `master`, worktree `C:\wt\hub`, database `AgentPlatformHub`, ports 87xx. Follow `CLAUDE.md`. Specialists in the foreground, one at a time.
- Status docs not edited on the branch; ready-to-paste blocks in the report.
