---
name: build-approval-routing
description: Tier 9 — lets approvals keep moving when people are unavailable: reassign, and visible SLA escalations and notification history.
---

# Build: Approval Routing

## Tier & dependencies
- Tier: 9
- Depends on: `build-approval-inbox-ui`
- Blocks: nothing currently planned

## Source of truth
- `planning/component-technical-specification.md` §§5 and 23
- `planning/data-model-specification.md` §4.4

## Deliverables
- [ ] Reassign API and action with a required reason, recorded for audit
- [ ] Task detail shows `hitl.SlaEscalations` and `hitl.NotificationLog`
- [ ] Overdue and escalated filters in the inbox
- [ ] Bulk approval is explicitly excluded unless the owner asks for it

## Definition of done
- [ ] Only permitted users can reassign, and a reassigned task can't be resolved by the old assignee unless they still qualify
- [ ] Reassigning during a resolve can't create a double decision
- [ ] Full test suites pass

## Do not
- Do not let a run's author approve their own task through reassignment
