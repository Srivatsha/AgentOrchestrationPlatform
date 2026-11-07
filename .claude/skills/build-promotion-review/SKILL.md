---
name: build-promotion-review
description: Tier 9 — adds the review step the atlas shows: authors request promotion, and approvers decide from a queue.
---

# Build: Promotion Review

## Tier & dependencies
- Tier: 9
- Depends on: `build-permission-enforcement`, `build-workflow-registry`, `build-release-console`
- Blocks: nothing currently planned

## Source of truth
- `planning/platform-flow-atlas.html` §04
- `planning/component-technical-specification.md` §§4 and 23

## Current state (2026-11-05)
`master` already decides who may promote per environment through `ref.EnvironmentCodes.RequiresSeparateApprover` plus tenant policy, and refuses invalid versions through a server-side gate with `promotion-check`. Build on both. This chunk adds only the request and queue step, for environments that require a separate approver.

## Deliverables
- [ ] A promotion request state with requester, version, target environment, and note
- [ ] Request, approve, reject, and withdraw APIs
- [ ] Approver queue with graph diff against the live version
- [ ] Studio's Promote action becomes a request where policy requires review
- [ ] Add the queue to the Release > Environments section built by `build-release-console`, with a pending count, not to the run Approvals section

## Definition of done
- [ ] Maker-checker holds: a requester cannot approve their own request
- [ ] A request for a version overtaken by a newer promotion is flagged
- [ ] The promotion history records requester and approver
- [ ] Full test suites pass

## Do not
- Do not allow a path that promotes to a review-required environment without an approval
- Do not reuse `hitl.ApprovalTasks`, which belongs to running workflows
