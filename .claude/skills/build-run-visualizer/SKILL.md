---
name: build-run-visualizer
description: Tier 8.5 — the run detail page shows the run's workflow graph with live node status beside the existing timeline, plus a step-by-step details drawer.
---

# Build: Run Visualizer

## Tier & dependencies
- Tier: 8.5
- Depends on: `build-console-design-system`, `build-execution-console`, `build-release-console`, `build-permission-enforcement`, `build-code-viewer`
- Blocks: nothing currently planned

## Source of truth
- Owner request, 2026-11-07, recorded below
- `planning/component-technical-specification.md` §§1, 7 and 22
- `planning/platform-flow-atlas.html` §03, the run-state machine

## Owner request (2026-11-07)
- Run detail shows the visual workflow in one pane and the existing timeline in the right pane.
- A button opens step-by-step logs.
- "Logs" means step details: input, output, attempts and errors, timing, approval decisions, and model, tokens and cost for agent steps.
- Service log lines are out of scope. They need log collection first, and belong with the Operations console.

## Current state (2026-11-07)
- **Run detail:** `RunDetailPage` renders the timeline from `GET /api/v1/runs/{id}/timeline`. That response carries node steps, statuses, errors, input and output, and every run records its pinned version.
- **Graph component (corrected 2026-11-11 by the coordinator):** `ReadOnlyGraphView` is a structured LIST of nodes, not a drawn diagram, so it is not the visual the owner asked for. The visual is Studio's `GraphCanvas` (`src/features/studio/components/Canvas/GraphCanvas.tsx`, with `NodeShape`, `EdgeLine` and `layout.ts`). It needs `positions`, from auto layout plus the saved layout at `GET /api/v1/workflow-studio/layouts/{workflowId}` (`studio/api/workflowLayoutClient.ts`), and it has no read-only mode yet.
- **Run badges in history:** Studio's old run-status node badge and `GraphCanvas` `runVisuals` prop were removed in `62de08b`. `git show 62de08b^:frontend/console/src/studio/components/Canvas/NodeShape.tsx` and `GraphCanvas.tsx` show the previous overlay, which can be revived.
- **Version graph source:** the run summary carries `workflowVersionId` (`api/types.ts`). The Registry already serves `GET /api/v1/workflows/{workflowId}/versions/{versionId}` under `workflows.view`, which the Console already calls for Studio, so no new Gateway route should be needed.
- **Status badges:** Studio's run-status node badges were removed in `build-studio-run-polish` as unused.
- **Redaction and permissions:** Gateway run data is redacted (`build-permission-enforcement`). Graph reads need `workflows.view`.

## Deliverables
- [ ] **Split layout:** the run detail page has the graph on the left and the existing timeline on the right. It uses the design-system `PageHeader`, `Toolbar` and tokens. The divider can be resized and the timeline can be collapsed, and the panes stack on narrow screens.
- [ ] **Graph of the pinned version:** load the graph of the exact version the run executed, never the live or latest one. Use the Registry version read above. Add a Gateway route only if that proves impossible, and record why.
- [ ] **Read-only canvas:** add a `readOnly` mode to `GraphCanvas`: no drag, no connect, no add-next or delete, no keyboard edits. Pan, zoom, minimap and selection still work. Use the workflow's saved layout, so the picture matches Studio, with auto layout as the fallback.
- [ ] **Status overlay on the read-only canvas:** done, running, failed, waiting (approval or timer), retrying, cancelled and not reached, plus highlighted edges that were taken. Every state has a legend entry, and none relies on colour alone: each gets an icon or pattern too.
- [ ] **Live updates:** the overlay refreshes with the page's existing polling, which stops at a final state.
- [ ] **Linked selection:** clicking a node highlights and scrolls to its timeline entry, and clicking an entry highlights the node. The selection is held in the URL (`?step=`).
- [ ] **Sub-workflows:** a `workflow.call` node links to its child run.
- [ ] **Step details drawer:** opened by a "Step details" toolbar button or by selecting a node. It moves step by step with Previous and Next and keyboard arrows. For each step it shows:
  - input and output, as the Gateway returns them, redacted;
  - attempts and retries with their errors, and timing;
  - for approvals: assignee, decision, resolver and comment;
  - for agent steps: model, tokens and cost, where recorded.
- [ ] **Status docs:** update the Console section of `docs/platform-status.md`, and add an entry to `docs/implementation-log.md`.

## Definition of done
- [ ] **Component tests:** the overlay maps every run status and node outcome; linked selection works both ways; the drawer's Previous and Next and keyboard work; and loading, empty, error and 403 states are covered (including 403 on `workflows.view` only).
- [ ] **Version test:** a run started on v1 still shows v1's graph after v2 is promoted.
- [ ] **Browser test:** start a real run with an approval, watch the node change from running to waiting to done, and open step details for each step. Use an isolated database.
- [ ] **Builds and tests pass:** `npm run build` and the full Console suite, run from `frontend/console`, plus any Gateway tests if a route was added.

## Do not
- Do not render the canvas draft or the latest version for a run.
- Do not show unredacted payloads, or add a "show raw" control.
- Do not read `execution.NodeExecutionLog` or service log files.
- Do not fork `GraphCanvas` or `NodeShape`. Extend them with optional `readOnly` and overlay props, so Studio editing is unchanged (its existing tests must pass untouched).
