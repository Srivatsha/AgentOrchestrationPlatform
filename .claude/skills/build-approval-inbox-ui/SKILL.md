---
name: build-approval-inbox-ui
description: Tier 6 — an approval inbox a person can actually decide from: real assignee, run context, resolved history, and honest errors.
---

# Build: Approval Inbox UI

## Tier & dependencies
- Tier: 6
- Depends on: `build-run-operations`, `build-console-ui`
- Blocks: `build-approval-routing`, `build-notifications`

## Source of truth
- `planning/component-technical-specification.md` §§1, 5, 22, and 23
- `planning/platform-flow-atlas.html` §§02 and 04

## Deliverables
- [ ] Remove the literal `dev-approver` and the "returns 503" copy
- [ ] Show the real assignee on the inbox and on the run's waiting banner
- [ ] Show workflow name and version, node name, run input, preceding output, and a link to the run
- [ ] A resolved tasks view with decision, resolver, comment, and time
- [ ] Map 403, 404, and "already handled" to clear states
- [ ] Hide Approvals from the nav for roles that cannot use it

## Definition of done
- [ ] Component tests mock `IApprovalClient` and cover loading, empty, error, 403, and already-handled states
- [ ] A browser test approves and rejects a real paused run, and two sessions cover the double-resolve race
- [ ] Grep finds no `dev-approver` in shipped code
- [ ] `npm run build` and the full Console test suite pass

## Do not
- Do not decide permission on the client beyond hiding a button
- Do not display a Credential-type asset's value in any run data
