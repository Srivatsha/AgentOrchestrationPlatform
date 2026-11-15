---
name: build-console-nav-consolidation
description: Tier 10 — removes the duplicate Queues and Assets left-nav items (Queues become a tab of Runs, project assets live in the Projects page, shared tenant-wide items get a home, old links redirect), and docks Workflow Studio's Properties and Assistant panels in one full-height right pane, Visual Studio style.
---

# Build: Console Navigation Consolidation

## Tier & dependencies
- Tier: 10
- Security depth: **none** (screens and routes only; no backend or permission change).
- Depends on: `build-console-orchestrator-modules`, `build-queue-operations`, `build-project-scoping`, `build-execution-console`
- Runs after `build-connector-operations-catalog` and `build-membership-hardening`, and before `build-agent-sharing`.
- Run by the **Frontend Architect**. Builder: **UI Dev**. **QA Engineer** reviews.

## Source of truth: owner decision, 2026-11-15
"Do we need Queues and Assets as separate left navs when they are already in the Projects sub-tabs and associated to projects? Queues could move into Runs." Owner accepted:
- **Queues:** remove from the left nav. Execution > **Runs** gets tabs **Runs | Queues**, with the full current Queues page (list, items, add item, re-queue, failure details, paging, live updates) as the Queues tab. "All projects" and shared queues (no project) stay available there. A project's Queues tab links to the same view, filtered to that project.
- **Assets:** remove from the left nav. Project assets live in **Projects > Assets**. Shared tenant-wide assets (no project) get a **"Shared"** entry at the top of the Projects page list, beside the projects, showing shared assets and shared queues. Its Queues tab links to Runs > Queues filtered to shared.

## Current state (master `194fbca2`)
- `frontend/console/src/components/navConfig.tsx` is the single nav definition:
  - Execution: Runs, Approvals, Queues (`/queues`, `scoped`);
  - Configure: Projects, Assets (`/assets`, `scoped`), Users, Personas, Models.
- `queues.WorkQueues.ProjectId` and `assets.Assets.ProjectId` are nullable (migrations 0016 and 0017). A null project means shared across the tenant.
- Project scope lives in the URL (`?project=` / "All projects"; `build-project-scoping`). `scopedNavTarget` and `currentProjectScope` are in `AppShell.tsx`.
- Shared components: `Tabs` (with `urlParam`), `PageHeader`, `data-table`, `EmptyState`.

## Deliverables
1. **Left nav:**
   - Execution: Runs, Approvals;
   - Configure: Projects, Users, Personas, Models;
   - Overview, Build and Release are unchanged.
2. **Runs page:** `Tabs` with `urlParam="tab"` (`runs` default, `queues`). The Queues tab reuses the existing Queues components unchanged in behaviour and keeps the project scope.
3. **Projects page:** a "Shared" entry at the top of the list (not a real project row), with Assets and Queues views for tenant-wide items. Project and Shared Queues tabs link to `/runs?tab=queues` with the right scope.
4. **Redirects:** `/queues` and its query strings go to `/runs?tab=queues` with the same scope; `/assets` goes to Projects (selected project's Assets tab, or Shared for "All projects"). Deep links to a queue or an asset still resolve.
5. **Permissions:** unchanged. Each tab and action keeps its current gating.
6. **Help pages:** runs, queues, assets, projects and getting-started updated; old help links still resolve.
7. Browser e2e specs updated for the new paths (run when `E2E_REAL_STACK=1`; state it if not run).
8. **Studio right dock (owner, 2026-11-15, Visual Studio style).** Today the config panel and the AI Assistant are stacked in the right column, each at about half height. Replace that with one **full-height right dock**:
   - tabs **Properties | Assistant**, each using the whole height;
   - a **split** toggle that shows both with a draggable horizontal divider;
   - the dock's left edge drags to resize its width (sensible minimum and maximum);
   - a **collapse** button folds it to a thin icon strip so the canvas gets full width; clicking an icon reopens that tab;
   - selecting a node switches to Properties, and sending or opening the assistant switches to Assistant (unless split is on);
   - tab, split, divider position, width and collapsed state are remembered per user in browser storage (wrapped in try/catch; safe defaults if unavailable);
   - on narrow screens the dock becomes a slide-over drawer;
   - keyboard: the tabs follow the shared `Tabs` pattern; the collapse and split buttons are reachable and labelled.

   **No floating or undockable windows** (owner): the dock is fixed to the right side. Use the shared components and tokens; no change to what the panels contain. Component tests for tabs, split, resize limits, collapse, auto-switching, persistence and the narrow layout.

## Definition of done
- Component tests: nav items, Runs tabs with scope kept, Shared entry, redirects (with scope), deep links, permission gating unchanged.
- `npm run build`; full Console vitest (upper-case `C:\` path) passes; no backend changes (`git diff --stat` shows `frontend/` only).
- QA Engineer review. At most two revision cycles.

## Do not
- Do not change any backend route, permission or data model.
- Do not drop the "All projects" view for queues.

## Isolation
- Branch `feat/nav-consolidation`, worktree `C:\wt\nav`, no database needed (Console only), Vite port 5195 for any browser check. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Status docs not edited on the branch.
