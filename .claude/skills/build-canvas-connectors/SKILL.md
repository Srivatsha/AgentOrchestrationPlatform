---
name: build-canvas-connectors
description: Tier 10 (owner, 2026-11-25) — a professional Workflow Studio canvas: right-angle connectors from side ports, plain-word branch labels (Yes, No, On error, Approved, retry loop), the decision rule shown on the diamond, loops routed below the flow, a dot grid with a show/hide button, and Ctrl+wheel / pinch zoom toward the pointer, built as a reusable package (frontend/packages/flow-canvas). Console only, display only.
---

# Build: Canvas connectors

## Order and depth
- Owner, 2026-11-25: approved the mockup (claude.ai artifact "Studio Canvas Connectors") and the choices below. Runs after `build-setup-getting-started` (one chunk at a time). Frontend Architect; builder UI Dev (Sonnet); QA Engineer review (Sonnet). Console only: no backend, no migration, no change to the saved graph.
- Code lives in `frontend/console/src/features/studio/components/Canvas/` (`GraphCanvas`, `EdgeLine`, `canvasGeometry`, `layout`, `NodeShape`, `CanvasTools`), `studio/pages/WorkflowStudioPage.tsx` (zoom state), `runs/RunGraphPane.tsx` and `release/components/ReadOnlyGraphView.tsx` (read-only uses of the same canvas). No new libraries.

## Decisions (owner, 2026-11-25)
- **Right-angle connectors only.** No Straight / Curved switch. Today's curved drawing is replaced, not kept as a hidden option. Keep the routing in one function so another style could be added later.
- **Dot grid** in Studio, on by default, with a "Show dots" button in the canvas tools, remembered per user (localStorage, wrapped in try/catch). Not shown in run view or the Release preview.
- **Wheel zoom:** Ctrl+wheel (Cmd+wheel on Mac) and trackpad pinch zoom in and out, centred on the pointer. A plain wheel keeps scrolling the canvas (Shift+wheel scrolls sideways). Reason: plain-wheel zoom would hijack page scrolling and make two-finger trackpad scrolling zoom by accident. Same behaviour in Studio, the run graph and the Release preview.

## Reusable canvas package (owner, 2026-11-25)
The canvas will be reused in future projects. Build it as its own package now; do not publish it yet.
- **Location:** `frontend/packages/flow-canvas/` with its own `package.json` (`"name": "flow-canvas"`, `"private": true`, React as a peer dependency, no other runtime dependencies), `src/index.ts` as the only public entry, and a short `README.md` (what it does, the props, a minimal example).
- **Wiring without a workspace change:** the Console imports it through one alias (`@flow-canvas` → `../packages/flow-canvas/src`) in `vite.config` and `tsconfig`; Tailwind `content` and the Console's vitest `include` add the package's `src`, so one `npm install` and one `npx vitest run` still cover both. CI needs no new job.
- **Moves into the package (generic):** line routing and rounded corners, arrows, side ports, fork and join fan-out and fan-in drawing, loop routing, pan, Ctrl+wheel and pinch zoom, dot grid, minimap, selection, marquee, drag, connect and reconnect gestures, keyboard focus, and run-view styling hooks (taken, not taken, node state).
- **Stays in the Console (Swyft-specific):** node types and their catalog, how each node looks (passed in as a render function), the Yes, No, On error, Approved and retry loop wording and colours (passed in as a style per edge), the rule text on the diamond, Properties, validation, saving, undo and what run states mean.
- **The seam:** the Console passes nodes, edges, positions, a node renderer, an edge style function, zoom and the run overlay; the package reports intent back (select, move, connect, reconnect, zoom) and never saves or fetches anything.
- **Boundary rule, enforced by a test:** nothing under `frontend/packages/flow-canvas/src` imports from `frontend/console`, `@/`, Swyft names, API clients or design tokens directly; colours come from CSS variables with defaults or from props. The test fails the build on a forbidden import.
- **Tests** for the generic parts live in the package next to their files; Swyft mapping tests stay in the Console.
- **Later, only when a second project needs it:** publish to a private registry with versions and release notes. Not in this chunk.

## Deliverables
1. **Side ports.** Lines leave from the side of the node that faces the flow and enter the opposite side, not the node centre. Horizontal layout: out right, in left; a target mostly below or above uses bottom/top. Vertical layout mirrors this.
2. **Right-angle routing.** Orthogonal paths with rounded corners (about 10 px radius): straight when ports line up; one bend when one end is horizontal and the other vertical; two bends through the midpoint otherwise. Arrowhead aligned with the last segment. No obstacle avoidance in this chunk; document that limit.
3. **Decision corners.** A decision's outgoing lines use the diamond's corners: Yes from the right (or bottom in vertical layout), No from the bottom (or right). Several Yes/No edges share their corner.
4. **Plain-word labels**, display only (the graph keeps `Always`, `OnSuccess`, `OnFailure`):
   - Decision: `OnSuccess` shows **Yes** (green), `OnFailure` shows **No** (orange), labelled near the source.
   - Human approval: `OnSuccess` shows **Approved** (gold). A rejection ends the run Cancelled, so no line.
   - Any other node: `OnFailure` shows **On error**, red and dashed. `OnSuccess` and `Always` stay unlabelled.
   - The loop-closing edge shows **retry loop** in its own colour.
   - Colours come from design tokens (add tokens if needed), pass contrast in light and dark, and never carry meaning alone (the label always shows). Screen-reader text uses the same words.
5. **Rule on the diamond.** A decision shows its rule in plain words, for example `match ≥ 95%?`, built from Field, Operator and ExpectedValue (the operator shown as a symbol or short phrase), truncated with the full text in the tooltip. Unconfigured: "Set a rule".
6. **Loops below the flow.** A loop-closing edge that would cross the main flow routes out the bottom of its source, along underneath, and up into its target; a short back edge with a clear vertical path may go straight.
6a. **Parallel fork and join** (mockup board "Parallel branches"): fork and join drawn as a gateway diamond with a plus, distinct from the decision diamond. Fan out: one line leaves the fork's right corner to a shared vertical trunk and splits into each branch with rounded corners; branches carry no labels. Fan in: each branch runs right to a shared trunk just before the join, so short and long branches arrive at the same point, with one arrowhead into the join. The join shows "waits for all N". The fork's OnFailure line leaves the bottom corner as a dashed On error line. In run view each branch shows its own progress and the join shows "k of N finished". For-each uses the same fan-out drawing for its body.
7. **Run view kept.** Taken edges, untaken edges and node run states keep today's meaning and colours on the new routing, in the run graph and the Release preview.
8. **Dot grid and wheel zoom** as decided above. The dots pan and zoom with the content (an SVG pattern in canvas units), and stay faint in both themes. Wheel zoom uses the existing 40%–200% bounds, keeps the point under the pointer fixed, and stops the browser's own page zoom only while the pointer is over the canvas (a non-passive wheel listener on the canvas element only).
9. **Tests** next to each file: routing geometry (straight, one bend, two bends, rounded corners, arrow direction), decision corner ports, label mapping per node type and condition, loop routing, rule text formatting, dot toggle persistence, Ctrl+wheel zoom bounds and pointer anchoring, plain wheel does not zoom. Update existing canvas tests that assert curved paths.
10. **Docs.** Header and doc comments with Steps per the repo rules. Update the Workflow Studio help page in `frontend/console/src/features/help/content/` (line meanings, dots, zoom), `docs/platform-status.md` and `docs/implementation-log.md`.

## Do not
- Do not change the saved graph shape, the node type catalog or any backend code.
- Do not add a diagramming or graph library.
- Do not add a connector-style switch, snap to grid, draggable bend points or routing around nodes (later, if needed).
- Do not touch AgentPlatformDev or the owner's services and ports (5000, 5173-5180, 8443). Run the Console suite (`npx vitest run` from an upper-case `C:\` path) and `npm run build`.
