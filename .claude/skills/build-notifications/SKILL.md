---
name: build-notifications
description: Tier 11 — an in-app notification center for tasks assigned to you, escalations, and run outcomes you follow.
---

# Build: Notifications

## Tier & dependencies
- Tier: 11
- Depends on: `build-approval-inbox-ui`, `build-execution-console`
- Blocks: nothing currently planned

## Source of truth
- `planning/component-technical-specification.md` §§1, 5, and 23

## Deliverables
- [ ] A per-user notification store and read API
- [ ] Bell and list in the Console shell, with read state
- [ ] Notifications for assigned tasks, escalations, and failed runs you started
- [ ] A link from each notification to its task or run

## Definition of done
- [ ] Users see only their own notifications, and tenant scoping is tested
- [ ] Duplicate events create one notification
- [ ] Full test suites pass

## Do not
- Do not add Teams or Slack delivery unless the owner asks; SMTP already exists
- Do not put run payloads in notification text
