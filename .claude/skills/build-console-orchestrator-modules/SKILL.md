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
- `planning/component-technical-specification.md` §§15–19 — the five backend contracts these modules consume
- `frontend/design-tokens/tokens.css` — the same shared design-token source Console and Studio already both extend from; this chunk adds no new tokens without updating that file first, per its own README's discipline

## Scope
This is a **revision/extension of the existing, `Approved` `build-console-ui` app**, not a new
app — work happens inside `frontend/console/`, reusing its existing `AppShell`, `TenantContext`,
`ClientProvider`, auth, and routing exactly as Tier 3 built them. Five new modules, each with its
own narrow client interface injected the same way `IWorkflowRunReadClient`/`IApprovalClient`
already are:

1. **Dashboard** — new default route; summary cards (run/approval/queue/cost/agent-activity) backed by `IDashboardClient` over `build-platform-dashboard`'s endpoints
2. **Projects** — list/create/archive; a project switcher in `AppShell` that scopes every other module's queries, mirroring how `TenantContext` already scopes everything to a tenant
3. **Queues** — list queues, inspect item status/retry history, manually add/requeue an item; the item table is the one place in this app doing high-frequency polling, reconciled the same optimistic way approval resolution already is
4. **Assets** — list/create/edit typed assets; `Credential`-type rows show only name and scope, **never** a value or a reveal control
5. **Personas** — list personas and their granted permissions; assign/revoke a persona for a user, with every mutating call re-validated server-side (this module's blast radius is the highest in the app — see the addendum's own note)

## Deliverables
- [ ] `IProjectClient`, `IQueueClient`, `IAssetClient`, `IPersonaClient`, `IDashboardClient` — five narrow interfaces, each with a real HTTP implementation and a fake/mock for component tests, same pattern as Tier 3's existing clients
- [ ] Project switcher state lives wherever `TenantContext` already lives (URL or session) — not a second, parallel ad hoc store
- [ ] "All projects" is an explicit, selectable scope everywhere a project filter appears — never a silently-applied default that hides cross-project data without the user choosing it
- [ ] Credential-type assets render with zero code path capable of displaying or logging a value — verified by the Architect reading the component, not asserted by the specialist alone
- [ ] Every mutating Personas-module call (assign/revoke) surfaces a real 403 as an error state when the server rejects it — no module here ever locally computes "can this user do X" for anything beyond hiding a button

## Definition of done
- [ ] Component tests mock the five new client interfaces, never the network layer directly (same convention as Tier 3)
- [ ] An E2E or integration test proves the project switcher actually re-scopes at least one other module's query (e.g. switching projects changes the Queues list shown)
- [ ] A real test confirms no DOM node, network payload, or console log anywhere in the Assets module ever contains a credential value — grep the rendered output and the client code, don't just read the component and assume
- [ ] Personas module: a real test simulates a server-side 403 on an assign/revoke call and confirms the UI surfaces it as an error, not a silent no-op or a false success
- [ ] Full rebuild (`npm run build`) and full test suite re-run clean alongside Tier 3's existing tests — this chunk must not regress anything `build-console-ui` already shipped

## Do not
- Do not fork a second frontend app — this extends `frontend/console/` in place
- Do not add a new design token without first adding it to `frontend/design-tokens/tokens.css` and its README, re-read fresh immediately before editing (the same concurrent-write discipline already established there)
- Do not give the Personas module's UI any client-side authorization shortcut — every mutating action re-checks server-side, full stop
- Do not render a Credential-type asset's value anywhere, including in a dev-only debug view
