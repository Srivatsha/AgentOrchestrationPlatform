---
name: build-studio-run-polish
description: Tier 8 — restores the Studio test-run conveniences lost when the run panel moved to Release, and tidies what that move left behind.
---

# Build: Studio Run Polish

## Tier & dependencies
- Tier: 8
- Depends on: `build-release-console`, `build-execution-console`
- Blocks: nothing currently planned

## Source of truth
- `docs/platform-status.md`, Console section, "Limits"
- The `build-release-console` row in `.claude/build-status.md`
- `planning/component-technical-specification.md` §§1 and 23

## Current state (2026-11-07)
Since `b12d733`, Studio's Test run starts the promoted version with `{}` input and opens the run in Runs. When the old run panel was removed, three things went with it:
- the JSON input box;
- the warning that unsaved edits are not in the promoted version;
- the "nothing is promoted, promote it?" shortcut.

## Deliverables
- [ ] **Test run input:** Test run opens a small dialog with a JSON input, validated before sending, which remembers the last input per workflow for the session. Plain Enter runs with the last input.
- [ ] **Unsaved-edits warning:** when the canvas has edits that are not in the version promoted to Dev, Test run says so and offers "Promote…" or "Run the promoted version anyway".
- [ ] **Nothing promoted:** when nothing is promoted to Dev, Test run offers to open the release page on the Promotions tab instead of showing an error.
- [ ] **Save version while loading:** Save version is disabled while the draft is loading.
- [ ] **Unused code:** remove the unused `GraphCanvas` `runVisuals` prop and the `NodeShape` run badge, or wire them to the latest run if that takes little code. Record which in the report.
- [ ] **Stale header:** fix the stale header in `frontend/console/src/features/runs/hooks/useRunTimeline.ts`.
- [ ] **Status docs:** update the Console section of `docs/platform-status.md` and add an entry to `docs/implementation-log.md`.

## Definition of done
- [ ] Component tests cover invalid JSON, the unsaved-edits branch, the nothing-promoted branch, and Save version disabled while loading.
- [ ] A browser test edits the canvas, sees the warning, runs with a custom JSON input, and lands on the run in Runs showing that input.
- [ ] `npm run build` and the full Console test suite pass.

## Do not
- Do not bring the run panel back into Studio. Runs stay in Execution.
- Do not run the canvas draft. Test run always runs the promoted version.
- Do not edit `src/features/release/**` beyond linking to it.
