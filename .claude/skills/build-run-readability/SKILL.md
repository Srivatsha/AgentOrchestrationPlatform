---
name: build-run-readability
description: Tier 10 (owner, 2026-11-25) — one readable run page for every kind of run: an Issues list, a Steps tab (grid of every step, newest first, expandable rows with details and metrics, nested agent tool calls and sub-agents), formatted JSON everywhere in the Console, and step payloads served without the 8,000-character cut.
---

# Build: Run readability

## Order and depth
- Owner, 2026-11-25: approved the mockup "Run Readability" (claude.ai artifact https://claude.ai/artifact/6uCsavyM4dFwG5ikL3vP6s, one board). Starts after starter agents phase 2 merges, before "Connections without plumbing". One chunk at a time; the owner tests before merge; no agent screenshots.
- Frontend Architect; builders UI Dev and Backend Dev (Sonnet); QA Engineer (Sonnet) short. No Security Engineer unless masking or permissions change (they must not: same run access rules, same secret masking).

## Why (what the owner hit)
- Tool arguments and results are JSON inside JSON strings, shown as one escaped line: unreadable.
- `RunStepDetailsService.MaxPayloadLength = 8_000` cuts a step's input/output mid-JSON; a browser agent's output was lost.
- Problems (refused tool calls, artifact store not configured, near-limit rules) are buried in the payload.

## Deliverables
1. **One run page for every run** (agent, deterministic or mixed). Header totals: steps, agent steps, model calls, cost, duration; a run with no agents shows 0 model calls and $0.00 (no separate page).
2. **Issues list** under the header, one issue per row: severity (Error, Warning, Note), message, action on the right (Go to step / How to fix / Show full). Sources: refused or failed tool calls (grouped by code), failed steps, artifact store not configured (screenshots or extracts not saved), near-limit rule results, outputs larger than the inline limit. Plain language; no secrets.
3. **Steps tab** (beside Overview, Graph, Output, Timeline): a grid, newest first, columns Time, Step, Kind (Agent, Tool, Rule, Decision, Transform, Approval), Outcome chip (Succeeded green, Refused/Failed red, Not saved/near limit amber), one-line Result, Model (agent rows: calls and cost; others "—"), Duration. Filters: Outcome (All, Problems only), Kind, text search. Shared pager. Live refresh while the run is going.
4. **Expandable rows** (click to expand in place, again to collapse). Every step: name and id, start/end, duration, attempts/retries, inputs and outputs as formatted JSON (Copy, Show full, masked values marked), error code with plain fix, trace link. By kind:
   - Agent: agent and pinned version, model, tokens in/out, cost, iterations, tool calls (succeeded/refused), model time vs tool time; its tool calls nested (newest first, "Show all N"), each expandable to arguments/result/duration/refusal reason; **sub-agents** nested one level deeper with their own calls and cost (counted in the parent and the run total; each further level indents).
   - Tool: connection and operation, login used by NAME only, rows or bytes, HTTP status, truncated flag, links to stored artifacts.
   - Rule / Decision: each rule with inputs, value, limit, result; branch taken; near-limit flag.
   - Transform: records in/out, fields mapped. Approval: assignee, decided by, decision and comment, wait time, SLA met or escalated.
   Show what is already recorded; where a metric is not recorded today, leave it out and list it as a follow-up (do not invent).
5. **Formatted JSON everywhere**: the shared JSON viewer decodes strings that are themselves JSON (recursively, bounded), pretty-prints, folds long arrays ("▸ N more"), has Copy and search; every Console screen that shows raw or one-line JSON uses it (run steps, Studio test panel, approvals, audit, tool results).
6. **No 8,000-character cut for the Steps tab**: a paged API returning steps and nested tool calls as structured records (each field capped separately with a truncated flag) plus a "full payload" route per step or call for Show full, under the same run access rules (IProjectAccessPolicy, same 404) and the same secret masking (IRunSecretMasker). Routes `[Audited]`/`[NotAudited]` per the architecture test.
7. Tests next to files; help page for Runs updated; status docs.

## Do not
- No new run permissions, no change to masking rules, no migration unless a recorded metric truly needs one (then the next free number).
- No change to how runs execute.
