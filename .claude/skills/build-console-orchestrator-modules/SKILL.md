---
name: build-console-orchestrator-modules
description: Tier 5 — adds Dashboard/Projects/Queues/Assets/Personas modules to the already-Approved Console app, closing the gap against orchestrator-console parity.
---

# Build: Console Orchestrator Modules (Dashboard, Projects, Queues, Assets, Personas)

## Tier & dependencies
- Tier: 5 — do not start until Tier 4 and Tier 4.5 all show `Post-Completion: Approved`
- Depends on: `build-console-ui` (Tier 3, `Approved` — this chunk extends the same `frontend/console/` app, it does not fork a new one), `build-projects-service`, `build-queues-service`, `build-assets-service`, `build-identity-access-service` (Tier 4), `build-platform-dashboard` (Tier 4.5)
- Blocks: nothing currently planned

## Source of truth
- `planning/component-technical-specification.md` §1's "Addendum (2026-10-02)" — the five new modules and their client-interface split
- `planning/component-technical-specification.md` §§15–19 — the five backend contracts these modules consume (amended 2026-11-07: §15 `IProjectService.UpdateAsync`, §16 `IWorkQueueManagementService` and its re-queue and retry-history rules, §17 `IAssetManagementReader`, and §19's one-summary shape are now in the spec)
- `planning/component-technical-specification.md` §1 "Navigation and the Release console" and §23's default decisions
- `frontend/design-tokens/tokens.css` — the same shared design-token source Console and Studio already both extend from; this chunk adds no new tokens without updating that file first, per its own README's discipline

## Scope
This is a **revision/extension of the existing, `Approved` `build-console-ui` app**, not a new
app — work happens inside `frontend/console/`, reusing its existing `AppShell`, `TenantContext`,
`ClientProvider`, auth, and routing exactly as Tier 3 built them. Five new modules, each with its
own narrow client interface injected the same way `IWorkflowRunReadClient`/`IApprovalClient`
already are:

1. **Dashboard** — new default route; summary cards (run/approval/queue/cost and recorded sessions) backed by `IDashboardClient` over `build-platform-dashboard`'s endpoints. Amended 2026-11-07: `IDashboardClient` has two methods, `getSummary(windowDays)` and `getProjectMetrics(projectId)`, matching §19's one-summary shape; the session card is labelled "Recorded sessions"
2. **Projects** — list/create/edit/archive. Amended 2026-11-07 (owner decision, §23 defaults): the **Project-tab model**. A project's page (`/projects/:projectId?tab=workflows|assets|queues|runs`) scopes those four tabs to that project. The standalone `/runs`, `/queues` and `/assets` lists are tenant-wide and offer an explicit "All projects" choice next to a project filter. The selected project is held in the URL, not in `localStorage` or a second store. Archive asks for confirmation. This replaces the earlier "project switcher in `AppShell` that scopes every other module"
3. **Queues** — list queues, inspect item status and retry state, manually add an item, and re-queue a `Failed` or `Abandoned` item (§16: requires `queues.manage`, resets retries). "Retry history" means the current retry count plus the last error, with no per-attempt table (owner decision, 2026-11-07). The item table is the one place in this app doing high-frequency polling, reconciled the same optimistic way approval resolution already is
4. **Assets** — list/create/edit typed assets; `Credential`-type rows show only name and scope, **never** a value or a reveal control
5. **Personas** — list personas and their granted permissions; assign/revoke a persona for a user, with every mutating call re-validated server-side (this module's blast radius is the highest in the app — see the addendum's own note)

## Deliverables
- [ ] `IProjectClient`, `IQueueClient`, `IAssetClient`, `IPersonaClient`, `IDashboardClient` — five narrow interfaces, each with a real HTTP implementation and a fake/mock for component tests, same pattern as Tier 3's existing clients
- [ ] Amended 2026-11-07: the selected project lives in the URL (route or query parameter) — not in `localStorage` and not in a second, parallel ad hoc store
- [ ] "All projects" is an explicit, selectable scope everywhere a project filter appears — never a silently-applied default that hides cross-project data without the user choosing it. The Projects page must not silently select the first project
- [ ] Amended 2026-11-07: asset delete and project archive ask for confirmation, and a 403 on either is shown as an error
- [ ] Credential-type assets render with zero code path capable of displaying or logging a value — verified by the Architect reading the component, not asserted by the specialist alone
- [ ] Every mutating Personas-module call (assign/revoke) surfaces a real 403 as an error state when the server rejects it — no module here ever locally computes "can this user do X" for anything beyond hiding a button

## Definition of done
- [ ] Component tests mock the five new client interfaces, never the network layer directly (same convention as Tier 3)
- [ ] Amended 2026-11-07: an E2E or integration test proves project scoping works through the URL: a project's Queues tab shows only that project's queues, the standalone `/queues` list with "All projects" shows every queue, and choosing a project filter changes the list and the URL
- [ ] A real test confirms no DOM node, network payload, or console log anywhere in the Assets module ever contains a credential value — grep the rendered output and the client code, don't just read the component and assume
- [ ] Personas module: a real test simulates a server-side 403 on an assign/revoke call and confirms the UI surfaces it as an error, not a silent no-op or a false success
- [ ] Full rebuild (`npm run build`) and full test suite re-run clean alongside Tier 3's existing tests — this chunk must not regress anything `build-console-ui` already shipped

## Do not
- Do not fork a second frontend app — this extends `frontend/console/` in place
- Do not add a new design token without first adding it to `frontend/design-tokens/tokens.css` and its README, re-read fresh immediately before editing (the same concurrent-write discipline already established there)
- Do not give the Personas module's UI any client-side authorization shortcut — every mutating action re-checks server-side, full stop
- Do not render a Credential-type asset's value anywhere, including in a dev-only debug view
