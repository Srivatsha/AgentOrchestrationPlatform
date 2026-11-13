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
