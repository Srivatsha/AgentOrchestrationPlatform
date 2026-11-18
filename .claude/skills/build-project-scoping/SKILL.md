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

## Current state (checked by the coordinator on master `ab5880c`, 2026-11-11)
- **Store:** `frontend/console/src/features/projects/ProjectContext.tsx` keeps `selectedProjectId` in React state persisted to localStorage (`console.selectedProjectId`). Users: `AppHeader` (clears it on tenant switch), `ProjectDropdown`, `DashboardPage`, `ProjectsPage`, `studio/pages/WorkflowStudioPage.tsx` and `studio/components/PropertyEditor/BoundNodePropertyEditor.tsx`.
- **Selector placement (since `90fdff4`):** `ProjectDropdown` is no longer in the header. It sits in the Projects page header and the Workflow Studio toolbar's Project group. A tenant switch clears the selection and lands on the Dashboard; `useProjects` refetches per tenant.
- **Execution already does it right:** the Runs list keeps project and other filters in the URL with an explicit "All projects" choice (`8ab63b8`); Environments also has a project filter with "All projects" (`b12d733`). Reuse that pattern and its components rather than inventing a new one.
- **Nav:** Queues (`/queues`) and Assets (`/assets`) are already in the nav (Execution and Configure groups), so the brief's "reachable from the nav or removed" is met; they still need the project filter.
- **Assets page is changing:** `build-asset-secrets` (branch `feat/asset-secrets`, approved, waiting for the owner's merge) adds the Secret checkbox and hidden values to the Assets pages. Before your post-completion review, merge `master`, or `feat/asset-secrets` if it is still unmerged, and resolve conflicts in the Assets files carefully.
- **Parallel chunk:** `build-agent-invoke` (C:\wt\invoke) edits Studio's property editor (agent picker) and `help/content/workflow-studio.md`. Keep Studio changes to the project selection wiring only.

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
