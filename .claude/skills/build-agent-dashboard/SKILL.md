---
name: build-agent-dashboard
description: Utility chunk, outside the platform's Tier 0-3 build — a standalone HTML dashboard visualizing the multi-agent build system itself, who's named what, working on what, and each chunk's completed/in-progress/pending breakdown.
---

# Build: Agent Dashboard

## Tier & dependencies
- Tier: Utility (this observes the platform build, it isn't part of it — no Tier 0-3 dependency applies)
- Depends on: `.claude/build-status.md` and `.claude/agent-roster.json` existing as data sources
- Blocks: nothing

## Source of truth
- `.claude/build-status.md` — every chunk, its tier, Pre-Start/Post-Completion verdicts, revision cycles
- `.claude/agent-roster.json` — named agent instances: who, what type, what chunk, what status
- `.claude/skills/master-build-orchestrator/SKILL.md` — the Specialist routing table, for the agent-type badge per role
- Every `.claude/skills/build-*/SKILL.md` — Deliverables and Definition of Done lists, for the drill-down's completed/in-progress/pending breakdown

## Scope
A single self-contained HTML file, no backend, no build step, opened directly by a human. Data is embedded inline (a JSON blob in the page) as the baseline snapshot, so it always works opened straight from disk via `file://`. On top of that baseline, the page *attempts* a same-origin `fetch()` of the real `.claude/agent-roster.json` and `.claude/build-status.md` every 60 seconds to re-render from live data when it's actually being served over `http://`; when that fetch fails (as it always will under `file://`'s CORS restrictions), it falls back silently to the embedded snapshot and keeps re-rendering from that on the same interval. The page must never claim to be live when it's actually running on the fallback.

`dashboard-v2.html` is a separate, simpler page over the same sources, organized around what needs attention. The requirements below describe `dashboard.html`, which it does not replace unless the owner decides otherwise.

## Deliverables
- [ ] **Overview**: every agent in the roster — including `Offline` ones, not just active ones — shown as a named card: assigned name, a type badge (Architect / Manager / UI-UX-AX / Middleware-API / Security / Data Engineer / DevOps / Observability / QA / generic Team Member) with a distinct, consistent color per type, current/last chunk, and a presence indicator (a glowing dot for Online/Standing By, a dim/gray dot for Offline). Jarvis's card reads distinctly as the master agent, not just another entry in the list.
- [ ] **All chunks** view: every chunk from the ledger, including unassigned ones, so "nothing is happening here yet" is as visible as "this is in progress"
- [ ] **Drill-down**: selecting an agent or a chunk shows that chunk's Deliverables and Definition of Done items, each marked Completed / In Progress / Pending, plus revision-cycle count if any
- [ ] A visible "snapshot as of" timestamp plus a short note on how to regenerate the embedded data after the roster/ledger changes (`node .claude/tools/regenerate-dashboard-snapshot.js`)
- [ ] **Auto-refresh**: every 60 seconds, attempt a live `fetch()` of `.claude/agent-roster.json` and `.claude/build-status.md` (relative to this file's own location) and re-render from that data on success; fall back silently to the embedded snapshot on failure and keep re-rendering from it on the same interval. A small, honest "Live" / "Snapshot" indicator reflects whichever path actually executed (never hardcoded), alongside a "last checked" timestamp that updates every cycle regardless of mode.
- [x] **Architecture Diagram tab** (added 2026-11-17, owner request): renders the live `docs/architecture/swyft-architecture.drawio` with a bundled draw.io viewer (`vendor/viewer-static.min.js`, pinned v24.7.17, Apache 2.0; see `vendor/README.md`), loaded only when the tab opens. Own page tabs, zoom and fit; the viewer toolbar is not used, so no network calls. This is the one vendored script, an accepted exception to the no-external-dependency rule because it is a local file.
- [x] **Build Queue tab** and **What to Test tab** (2026-11-15): read `.claude/build-queue.json` and `.claude/test-guide.json` live.
- [x] **Lessons & Errors tab** (added 2026-11-14, owner request): failed tool calls from the whole `session-activity.jsonl`, grouped by cause, each cause linked to the rule in `.claude/agent-working-rules.md` that prevents it; behaviour after a failure (same-tool retries, identical re-runs, streaks of 3+); failures by tool; the rules in force; and all-time versus since-the-rules counts. Computed live on each refresh, and recalculated only when the log grows.
- [ ] **Holographic HUD theme**: a single deliberate dark theme referencing the Tony Stark / Jarvis holographic-display aesthetic — near-black background, glowing cyan/electric-blue accents, thin glowing (box-shadow, not heavy neon border) borders, a monospace typeface for headers and data, a subtle background grid/scanline texture, and a gentle pulse on Online presence dots that becomes a static glow under `prefers-reduced-motion: reduce`.

## Definition of done
- [ ] Opens correctly via a plain double-click / `file://` path: the live fetch fails silently under `file://`'s CORS restrictions and the page falls back to the embedded snapshot without ever throwing an uncaught error
- [ ] The fetch-then-fallback logic is real: both the live-render path and the snapshot-render path are reachable code, not a stub, and the Live/Snapshot indicator reports whichever one actually ran
- [ ] The 60-second refresh is actually wired via `setInterval` (~60000ms), covering both the fetch attempt and the "last checked" timestamp
- [ ] Every agent type has a distinct, consistent badge color
- [ ] Drill-down content is copied from the real Deliverables/Definition of Done text in each chunk's `SKILL.md`, not paraphrased or invented
- [ ] An unassigned/not-started chunk is visually and immediately distinguishable from an in-progress, completed, or blocked one
- [ ] `prefers-reduced-motion: reduce` is respected — the Online pulse becomes a static glow, not just a slower animation
- [ ] No external network or CDN dependency of any kind besides the same-origin `fetch()` calls to the roster/status files

## Do not
- Do not build this into the platform's own Console UI — it's a separate, standalone tool for observing the build process, not a feature of the shipped product
- Do not fabricate agent activity that hasn't actually happened — show unassigned chunks as unassigned
- Do not claim "Live" mode when the live fetch actually failed and the page is rendering from the embedded snapshot
- Do not ship a light-theme variant for this HUD look — it's a deliberate single dark theme by design
