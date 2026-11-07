---
name: build-execution-console
description: Tier 6 — the Console's Execution section: run list, run detail on the real timeline, start, cancel, run again, and live refresh.
---

# Build: Execution Console

## Tier & dependencies
- Tier: 6
- Depends on: `build-run-operations`, `build-run-status-sync`, `build-console-ui`
- Blocks: `build-workflow-insights`, `build-operations-console`, `build-project-scoping`

## Source of truth
- `planning/component-technical-specification.md` §§1, 22, and 23
- `planning/platform-flow-atlas.html` §03

## Scope
Today only Studio's run panel uses the timeline and start APIs. This gives operators the same abilities without Studio.

## Deliverables
- [ ] Sidebar Execution group with a Runs entry
- [ ] Run table showing workflow name, version, project, trigger, and status, with GUIDs secondary
- [ ] Filters for status, workflow, project ("All projects" explicit), and dates, held in the URL
- [ ] Working pagination using `nextCursor`
- [ ] `RunDetailPage` rebuilt on the timeline: node steps, failure reason, approval wait, input, output, and a back link
- [ ] Start, Cancel, and Run again actions, shown only where the state machine allows, with Cancel also added to Studio's run panel
- [ ] Live refresh that stops at a final state and pauses while the tab is hidden
- [ ] Project tabs held in the URL, so Back from a run returns to Runs; developer-only copy removed from run pages

## Definition of done
- [ ] Component tests mock client interfaces and cover loading, empty, error, and 403 states
- [ ] A test proves polling stops at a final state
- [ ] Run again states that it uses the currently promoted version before confirming
- [ ] A browser test starts, watches, and cancels a real run
- [ ] `npm run build` and the full Console test suite pass

## Do not
- Do not build a second runs client or timeline model; share Studio's
- Do not show an invented status such as "Cancelling"; show "Cancellation requested" as a fact
- Do not merge across projects on the client
