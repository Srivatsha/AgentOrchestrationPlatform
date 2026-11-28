---
name: build-studio-loop-frame
description: Queue step 12.5. Draws For Each loops as a framed area on the Studio canvas and the run page, via a GENERAL canvas frame component in the flow-canvas package (variant "loop" now; "zone" later), with authoring helpers and promotion warnings. Display and authoring only.
---

# Build: Studio Loop Frame

## Tier & dependencies
- Queue step 12.5 (after step 12 `build-tabular-file-reading`, merged ff91095b; before step 13)
- Depends on: `build-agent-studio-ui`, `build-execution-console`, `build-tabular-file-reading` (all merged)
- Blocks: a later "autonomy zones" frame variant (`zone`), which reuses the component built here
- Owner 2026-11-27: mockup approved (https://claude.ai/artifact/GLyh2KYatztW9SGDncKTGh). Owner 2026-11-28: build now, as a general frame.

## Source of truth
- FOR-EACH comment in `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/Orchestration/WorkflowOrchestration.ControlFlow.cs` (graph meaning: OnSuccess edge = body entry; a normal edge back to the `loop.foreach` node ends an iteration; Always edge = after the loop; OnFailure = failed loop; MaxItems default 50, ceiling 500)
- Canvas package `frontend/packages/flow-canvas` (FlowCanvas.tsx, routing.ts, geometry.ts, FlowNodeFrame.tsx, FlowEdge.tsx, index.ts is the only public entry)
- Studio `frontend/console/src/features/studio` (Canvas/GraphCanvas.tsx, Canvas/edgeStyle.ts, domain/nodeTypes/forEachNodeType.ts, domain/nodeTypes/readTableNodeType.ts, domain/dataMapping/bindingScope.ts, domain/validation/*, state/useCanvasController.ts)
- Run visualizer `frontend/console/src/features/runs` (RunGraphPane.tsx, RunStepDrawer.tsx, RunNodeSteps.tsx, steps/)
- Theme tokens `frontend/design-tokens/tokens.css` (light and dark; add new tokens there, never hard-code colours)
- `docs/platform-status.md`, `docs/implementation-log.md`, `.claude/build-queue.json` step 12.5

## What the approved mockup shows
- Canvas: a For Each is drawn as a framed area (warm gold tinted fill, gold border, rounded corners) with a header "For each row", a subtitle naming what is looped over ("rows from Read attachment, up to 500, one at a time") and a {{item}} chip. Steps inside the frame repeat for each item.
- The OnSuccess edge from the For Each into the body is labelled "each row" (wording from the collection: rows, items, ...). The loop-back edge from the last body step to the For Each is a gold dashed arrow labelled "next row". The Always edge leaving the frame is labelled "after all rows".
- Run page (reuses the canvas read-only): the same frame with progress "Row 6 of 8, 5 done, 0 failed", a thin progress bar, per-step pills such as "5 of 8 done"; selecting a step pages through each item's input and output using existing run step detail.
- Authoring: adding a For Each draws an empty frame; dropping steps into it wires the first one from the For Each (OnSuccess) and adds the loop-back from the last; dragging a step out moves it after the loop and reconnects; Max items defaults from the previous step (after Read table: its Max rows, up to 500) instead of 50; inside the frame the binding picker offers the item's fields (e.g. {{item.Amount}} from Read table columns when known); frames collapse to one box.
- Promotion warnings in Studio: a frame with no steps; a step inside that leads out of the loop other than via the loop-back; Max items lower than what the previous step can return.

## Deliverables
- [ ] **General frame component in `frontend/packages/flow-canvas`** (new file, e.g. `FlowFrame.tsx`, exported from `index.ts`): draws a rounded tinted rectangle behind a set of nodes, from a host-supplied description `{ id, variant: 'loop' | 'zone', memberNodeIds, collapsed, header (title, subtitle, optional chips), progress? }`. The package stays free of host knowledge: it has no idea what a For Each is. `variant` only selects a token set (`loop` gold now; `zone` may be wired but needs only a documented token placeholder and a unit test that it renders with a header slot for rules). Frame bounds are computed from member node rectangles plus padding and header height (pure function in geometry.ts, unit tested), including nested or overlapping frames not crashing.
- [ ] Frame drawn BEHIND edges and nodes, never stealing pointer events from nodes, edges or ports; clicking the frame header selects the owning node (host callback); collapse toggle is keyboard reachable and has an aria-label; frame has an accessible name.
- [ ] Collapsed frame: one box (the host node) with the member nodes and their internal edges hidden, and edges crossing the frame boundary attached to the collapsed box. Pure routing/helper tested.
- [ ] Loop-back and exit edges: gold dashed styling and labels through the existing `edgeStyle` mechanism in Studio (`Canvas/edgeStyle.ts`) with wording derived from the collection ("each row", "next row", "after all rows"; fall back to "each item", "next item", "after all items"). Keep the existing retry-loop (violet) styling for non-For-Each loops unchanged.
- [ ] **Frame membership derived from the graph, never stored**: a pure function in `features/studio/domain` (with tests) takes nodes and edges and returns, per `loop.foreach` node, the member set = nodes reachable from the OnSuccess edge until an edge returning to that For Each (the loop-back). Handles: empty body, nested For Each, a body that reaches the Always target (reported as leaving), cycles other than the loop-back, and missing edges. No new fields in the saved graph. If layout hints must be stored use only the existing node layout/position metadata.
- [ ] **Studio rendering**: GraphCanvas builds frames from that function and passes them to FlowCanvas. Adding a For Each draws an empty frame (reserved empty-body area with a hint "Drop steps here"). Moving a For Each moves its frame; frame never overlaps non-members: if layout would overlap, auto-place or push non-members using the existing layout helper (document the rule).
- [ ] **Authoring**: dropping a step into the frame wires first-step from the For Each (OnSuccess) and adds the loop-back from the last; dragging a step out of the frame reconnects it after the loop (Always) and repairs the loop-back; all of this as pure graph operations in `features/studio/domain` or `state`, with undo through the existing history reducer, unit tested. Adding a step "next" from the last body step stays inside the frame.
- [ ] **Max items default**: when a For Each is added or its source is set to the previous step, its MaxItems defaults from the previous step (Read table: its Max rows, capped at 500), else stays 50; a user-edited value is never overwritten. Tested.
- [ ] **Binding picker**: inside a frame the picker offers `{{item}}`, `{{item.index}}` style entries already supported by the runtime comment and, when the previous step is a Read table with known columns, `{{item.<Column>}}` for each column (extend `domain/dataMapping/bindingScope.ts`; look at the existing readTable column helpers). Unknown columns degrade to `{{item}}` only, never an error.
- [ ] **Promotion warnings** in the Studio validation (warnings, not hard errors, wired into the existing promotion warning surface and the ValidationPanel): empty frame; a body step with an edge that leaves the loop other than the loop-back; MaxItems lower than what the previous step can return (Read table Max rows). Each with a plain-language message and a click target on the node. Tests for each, plus a golden-test update only if the existing golden fixtures change (explain why).
- [ ] **Run page**: the run visualizer draws the same frame (read-only) with progress text "Row n of m, x done, y failed", a thin progress bar (role="progressbar", aria values) and per-step pills "k of m done", from data already returned by the run APIs/timeline hooks. Selecting a step pages through each iteration's input and output ONLY IF the existing run step detail already carries per-iteration data. If paging needs a backend or API change, leave paging out and record it as a follow-up in the implementation log. Do NOT change any backend.
- [ ] Keep the recent FlowCanvas fix: `measure()` skips updates when only the scrollbar toggles (no flicker); keep its test passing. Do not add `::-webkit-scrollbar` rules (jsdom mis-applies them).
- [ ] **Help**: update `frontend/console/src/features/help/content/workflow-studio.md` (and `runs.md` for the run page progress) to describe the loop frame, labels, Max items default, collapse, and the warnings.
- [ ] **Status docs**: update `docs/platform-status.md` (Console and flow-canvas sections: what works, limits, follow-ups) and add a dated 2026-11-28 entry to `docs/implementation-log.md` marked "not yet merged".

## Definition of done
- [ ] Unit tests for: frame bounds, collapse routing, membership derivation (empty, nested, leaving, cycles), drop-in wiring, drag-out rewiring, Max items default, binding scope, each of the three warnings, edge labels, frame progress rendering, frame hit-testing not blocking nodes, `zone` variant renders with a header slot.
- [ ] Component tests: Studio canvas renders the frame with header, labels and {{item}} chip for a For Each graph; the run page renders progress for a loop run fixture; frame collapse toggles by keyboard.
- [ ] Every new file has a header comment and every function a doc comment (with a "Steps:" walkthrough where there is logic).
- [ ] `npm run build` and the full `npx vitest run` pass from C:\wt\frame\frontend\console (upper-case C:).
- [ ] Both light and dark themes use tokens only; contrast of the gold text on the tinted fill is acceptable in both.
- [ ] No change to the saved graph format, the runner, any `.cs` file, any SQL, or `nodeTypes.server.json` (the node type parity test must still pass untouched).

## Do not
- Do not change the saved graph format, orchestration, the runner, any backend, or any migration. Frame membership is derived, not stored.
- Do not put For Each knowledge into `frontend/packages/flow-canvas`; it takes a generic frame description. The package must not import from the console app.
- Do not add third-party packages.
- Do not add `::-webkit-scrollbar` rules.
- Do not use ports 5000, 5173-5180, 8443. If a dev host is needed use side ports 8800, 8844, 5190 only via this worktree's `scripts\dev-services-up.ps1` with `-ConnectionString` pointed at AgentPlatformOwnerTest. Never create or drop a database.
- Do not take screenshots (the owner tests the UI).
- Do not edit `.claude/build-status.md` or `.claude/agent-roster.json`. Do not push or merge. Commits are plain: no AI or model mention, no Co-Authored-By.
- Do not duplicate the edge routing or layout logic; extend `routing.ts`/`geometry.ts` and Studio's `layout.ts`.
