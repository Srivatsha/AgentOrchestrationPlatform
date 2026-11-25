---
name: build-console-polish
description: Tier 10 (owner, urgent UX) — make the Console simple: plain-language screens that show what the user is doing, not how it is built; the agent, tool and connection editors in short sections with one status line and an always-visible Save/Publish bar; schemas as a field list with JSON under Advanced; a light theme with clear depth and real button states. Console only.
---

# Build: Console Polish (simplicity first)

## Order and depth
- **Owner, 2026-11-20:** "ui on light mode looks very plain" and "its not simple enough, it is complex" (on the agent editor screenshots: raw JSON schema, "Next draft (copy of version 1)", "There is no draft to publish", greyed-out Save/Publish at the bottom of a long page). Also in force: "it should be a simple platform, easy navigatable and config without compromising security".
- Runs now, beside `build-queue-consumer` and `build-destination-simplification`. **Console only:** no backend, schema, migration or API change. If a screen truly needs an API change, list it as a follow-up instead of building it.
- Run by the **Frontend Architect**. Builder: **UI Dev**. Reviewers: **QA Engineer** (tests) plus a design critique and an accessibility check (WCAG 2.1 AA: contrast in both themes, keyboard, focus, screen-reader labels) before the review. At most two revision cycles.
- `build-destination-simplification` will remove the allowed-hosts screens; do not polish them.

## Principles (apply to every screen touched)
1. **Say what the user is doing, in their words.** No internal names on screen (`submit_result`, `$schema`, "definition version", "revision", "manifest") unless under Advanced.
2. **One status line per object:** e.g. "Published v1 · your changes become v2 when you save", "Draft v2 · waiting for approval by someone else".
3. **Short sections** (tabs or collapsible panels) instead of one long page; the most common fields first, everything rare under **Advanced**.
4. **Actions always visible:** a sticky bar with the primary action (Save, Publish, Approve) and real enabled, disabled and busy states; a disabled action says why on hover or beside it.
5. **Fewer words:** helper text only where a wrong choice is likely; one sentence each.
6. **Destructive actions confirm** (owner §23 default), as today.

## Deliverables
1. **Agent editor** (Agent Hub > Agents > agent):
   - sections **Basics** (name, description, model, project), **Instructions**, **Input and output**, **Tools**, **Limits**, **Advanced**;
   - one status line (published version, draft, who can publish) replacing "Next draft (copy of version 1)" and "There is no draft to publish";
   - sticky Save draft / Publish bar;
   - **schemas as a field list** (field name, type, required, description; nested objects and arrays of objects; enum as a list of values), covering the keywords the starter templates use (`$schema`, `title`, `additionalProperties`, `pattern`, `minLength`/`maxLength`, `minimum`/`maximum`) so no starter schema falls back to raw JSON; JSON editing under **Advanced**, with nothing lost when switching;
   - version history collapsed by default.
2. **Tool editor and connection pages:** the same pattern (sections, status line, sticky actions, Advanced). The connection wizard keeps its steps; make its copy plainer and its Review step a short summary.
3. **Light theme with depth (single default, not a per-user option):** white cards on a slightly tinted page, clear section headings and spacing, the brand red on primary buttons and active tabs, visible borders and focus rings, real disabled styling; dark theme adjusted to match. Reuse the shape and depth token ideas from `build-console-soft-style`, through the existing global token system only (no per-screen colours).
3a. **Tabs (owner, 2026-11-20: "style the tabs as well. its flat as well"):** restyle the shared Tabs component so every tab row changes: a clear selected state (filled or raised segment in the brand colour, not only a thin underline), hover and visible focus, more padding, readable count badges in both themes, and page-level tabs visually distinct from section-level tabs. Also: the sticky action bar reserves its own space (never covers content), with the reason text beside the buttons; "Back to ..." links look like links with an arrow; editable fields look editable and read-only facts look read-only.
4. **Navigation check:** walk the left nav and the Agent Hub tabs; remove duplicates and dead ends; every page has a one-line purpose and a clear primary action. Report anything that needs an owner decision instead of changing the nav structure (owner nav decisions in `CLAUDE.md` stand).
5. **Help and docs:** update the help pages for the screens touched (Agent Hub, agents, tools, connections), `docs/platform-status.md` and `docs/implementation-log.md` ("not yet merged" sections), and the test guide entry.

## Parts (owner, 2026-11-20)
- **Part 1 (merged):** theme, left nav, underline tabs and the agent page from the approved mockup (scratchpad agent-editor-mockup-light.html), plus agent rename with the ID unchanged.
- **Part 2a:** every detail page (tool, connection and wizard copy, workflow, run, project, user) in the agent page's layout: breadcrumb, white header with status chip and actions, attached underline tabs, form plus Details card, no floating bar or banner.
- **Part 2b:** every list page (Agent Hub lists, Runs, Approvals, Projects, Users, Personas, Models, Environments, Dashboard) with a white page header (title, purpose, primary action) and white table cards; the navigation check; help pages.
- **Part 2b also fixes (owner test, 2026-11-20):** a Withdraw submission button on a connection waiting for approval (the server route exists); Edit or Continue setup on a Draft connection that reopens the wizard at Discover; the wizard must refuse to submit a relational connection whose only readable item is the pending_discovery placeholder (it let the owner submit one); a Discover action reachable from the Readable items tab.
- **Part 3 (owner approved the mockup 2026-11-24, "wow, looks good to me"):** every left-nav screen as in `main-screens-mockup.html` (this folder): Dashboard (header with project and period pickers and Start run, five KPI tiles, Recent runs, Waiting for you, Needs attention, Services), Workflow Studio (a LANDING page listing workflows with project, status and search filters and New workflow; clicking a workflow opens the Studio canvas page with its breadcrumb back to the list; the canvas page has a header with draft chip and Validate, Test run, Save, Request promotion; Canvas, Triggers, Versions, Comments tabs; palette, canvas, Properties), and Agent Hub, Environments, Runs, Approvals, Projects, Users, Personas and Models (header with purpose and actions, attached tabs, filter card, table card with status chips). Console only; no new backend data unless it already exists (omit a tile whose data is not available, and list it). Runs now beside test stability (owner one-time exception, 2026-11-24). No screenshots; the owner tests.
- Open owner decision: unique agent names within a project (needs a migration).

## Definition of done
- Before and after screenshots (light and dark) of the agent editor, tool editor, a connection page and the dashboard, attached to the report.
- Every starter template's output schema opens in the field list, edits round-trip to identical JSON, and switching Form and JSON loses nothing (tests).
- Status line and sticky actions tested for: no draft, draft unsaved, draft saved, waiting for a second person, published.
- Accessibility check passes in both themes (contrast numbers recorded).
- Console vitest and `npm run build` pass; no backend suite is needed unless something outside `frontend/console` changes (then the touched suites).

## Do not
- Do not change backend code, APIs, schema or migrations.
- Do not add a third-party UI library (owner: minimise hard-to-replace libraries); build on the existing components and tokens.
- Do not add a per-user theme toggle.
