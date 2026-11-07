---
name: build-project-scoping
description: Tier 8 — makes project scope explicit and consistent: selection in the URL, an "All projects" choice, and no silently selected project.
---

# Build: Project Scoping

## Tier & dependencies
- Tier: 8
- Depends on: `build-spec-reconciliation`, `build-console-module-fixes`, `build-execution-console`
- Blocks: `build-console-module-tests`

## Source of truth
- Gaps G4–G6 in the `build-console-orchestrator-modules` ledger row
- `planning/component-technical-specification.md` §§1 and 23

## Deliverables
- [ ] Selected project held in the URL, replacing the `localStorage` store
- [ ] An explicit "All projects" option replacing "No project selected"
- [ ] `ProjectsPage` no longer silently selects the first project
- [ ] Standalone `/queues` and `/assets` lists gain the same project filter as Execution, and are reachable from the nav or removed

## Definition of done
- [ ] A test proves changing project re-scopes a module's server query
- [ ] A test proves "All projects" is sent as an explicit server query, never a client-side merge
- [ ] Deep links restore the same scope after a refresh
- [ ] `npm run build` and the full Console test suite pass

## Do not
- Do not add a second selection store
- Do not query across tenants
