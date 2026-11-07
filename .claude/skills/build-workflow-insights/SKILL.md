---
name: build-workflow-insights
description: Tier 11 — makes workflows easier to manage: live version and status in the list, links to their runs, and cloning.
---

# Build: Workflow Insights

## Tier & dependencies
- Tier: 11
- Depends on: `build-execution-console`, `build-agent-studio-ui`
- Blocks: nothing currently planned

## Source of truth
- `planning/component-technical-specification.md` §§2, 4, and 23

## Scope
Templates, import, delete, comments, and audit already shipped in `build-studio-feature-pass`. This covers what remains.

## Deliverables
- [ ] Workflow list shows live version per environment, draft state, and last run outcome
- [ ] Open a workflow's runs in Execution, pre-filtered
- [ ] Clone a workflow into a new draft
- [ ] Decide with the owner whether draft test runs are wanted, then build or record the decision

## Definition of done
- [ ] Clone copies the graph but never triggers, promotions, or history
- [ ] Component tests mock client interfaces; full test suites pass

## Do not
- Do not let a draft run touch real credentials or production targets
