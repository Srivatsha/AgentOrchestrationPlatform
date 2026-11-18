---
name: build-release-console
description: Tier 6.5 — moves lifecycle work out of Workflow Studio into a Release > Environments section: what is live per environment, versions, promotions, and triggers.
---

# Build: Release Console

## Tier & dependencies
- Tier: 6.5
- Depends on: `build-execution-console`, `build-workflow-registry`, `build-agent-studio-ui`, `build-console-ui`
- Blocks: `build-promotion-review`, which puts its approver queue here, and `build-workflow-insights`

## Source of truth
- `planning/component-technical-specification.md` §§1, 4, and 23
- `planning/platform-flow-atlas.html` §04
- The owner's decision of 2026-11-07, recorded below

## Owner decision (2026-11-07)
Workflow Studio is too crowded. Split it by build-time versus run-time:
- **Studio keeps:** editing the draft.
- **The left nav gets:** what is deployed and what runs.
- **Left nav groups:**
  - Overview: Dashboard
  - Build: Workflow Studio, then Library later
  - Release: Environments
  - Execution: Runs, Approvals, Queues
  - Configure: Projects, Assets, Personas
- **Naming:** the product name stays "Workflow Studio".

## Current state (2026-11-07)
- **Studio toolbar:** Connect, Layout, View config, Versions, Promote, Run, Triggers, Comments, Save, More.
- **Drawers:** Versions and Promote share `StudioVersionsDrawer`. `RunPanel` and `TriggersPanel` are separate drawers.
- **Page component:** all of these are wired in the 955-line `WorkflowStudioPage.tsx`.
- **Registry per-workflow endpoints:**
  - `GET /workflows/{id}/versions`
  - `GET /workflows/{id}/promotions`
  - `GET /workflows/{id}/promoted`
  - `.../promotion-check`
  - promote, rollback, restore
  - trigger list, create and enable
- **Missing:** a tenant-wide overview of what is live in each environment.

## Deliverables
- [ ] **Left nav regrouped** into the five groups above. Coordinate with `build-execution-console`, which adds the Execution group, and keep one nav definition.
- [ ] **Overview endpoint:** a Registry read endpoint returning, per workflow, the version live in each environment, plus the latest draft. It is paged, tenant-scoped, and uses the existing Registry authorization pattern.
- [ ] **Environments list page:** one row per workflow, with a column per environment from `ref.EnvironmentCodes`, not hard-coded. It also shows a pending marker where a promotion is waiting, and project filtering that follows `build-project-scoping` if that chunk has landed.
- [ ] **Workflow release page, with tabs held in the URL:**
  - **Live config:** the read-only promoted definition per environment, through `ReadOnlyGraphView` plus the JSON view.
  - **Versions:** history, compare through `GraphDiffView`, and restore.
  - **Promotions:** promote, roll back, the promotion check result, and who promoted what and when.
  - **Triggers:** schedules and webhooks.
- [ ] **Move, don't rewrite:** reuse `VersionHistoryPanel`, `PromotionPanel`, `GraphDiffView`, `ReadOnlyGraphView`, and the Triggers panel content.
- [ ] **Studio toolbar reduced to:** Connect, Layout, Test run, "Promote…", Save, More.
  - "Promote…" opens the workflow's release page on the Promotions tab.
  - Test run starts the run and links to it in Runs.
  - View config moves into More.
  - A small Versions menu in Studio keeps "restore a recent version of my draft".
- [ ] **Studio cleanup:** remove the Studio drawers that moved, along with the state for them in `WorkflowStudioPage.tsx`.
- [ ] **Deep links** both ways: from Studio to release page to Runs, and from the release page back to Studio for the draft.
- [ ] **Test helper docs:** add doc comments to the undocumented helpers in `studio/components/Runs/runAndTriggers.test.tsx` and `runView.test.ts`. This was carried over from `build-execution-console`.
- [ ] **Status docs:** update the Console and Workflow Registry sections of `docs/platform-status.md`, and add an entry to `docs/implementation-log.md`.

## Definition of done
- [ ] **Overview endpoint tests** run against a real database and cover tenant isolation, one test per environment column, and paging.
- [ ] **Component tests** mock the client interfaces and cover loading, empty, error, and 403 states for both new pages.
- [ ] **Behaviour carries over:** the existing version, promotion, and trigger tests pass after the move, adjusted only for their new location.
- [ ] **Permissions hold:** a user who cannot promote sees Promotions read-only, and the server still refuses.
- [ ] **Browser test:** open a workflow in Studio, choose "Promote…", promote to Dev on the release page, see the Environments list show it, then use Test run and land on the run in Runs.
- [ ] **Builds pass:** `npm run build`, the full Console test suite, and the Registry tests.

## Do not
- Do not change promotion rules or the server-side promotion gate. This chunk moves UI and adds one read endpoint.
- Do not build the promotion review queue. `build-promotion-review` adds it here.
- Do not keep two copies of the version or promotion panels.
- Do not hard-code Dev, Staging, and Prod.
- Do not edit Studio files while the owner's other session is changing them. Check `git log` on `frontend/console/src/features/studio` before starting and merge `master` often.
