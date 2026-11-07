---
name: build-operations-console
description: Tier 11 — an Operations section for finding trouble: service health, stuck runs, active sessions, and links from dashboard tiles to the work behind them.
---

# Build: Operations Console

## Tier & dependencies
- Tier: 11
- Depends on: `build-run-status-sync`, `build-execution-console`, `build-permission-enforcement`, `build-observability-library`
- Blocks: nothing currently planned

## Source of truth
- `planning/platform-flow-atlas.html` §04, the Operate lane
- `planning/component-technical-specification.md` §§13 and 23

## Deliverables
- [ ] Health endpoints for the Runner, Registry, Approvals, and Broker, reported without a new Gateway path into the execution plane
- [ ] Stuck runs view, using a documented rule for each status
- [ ] Active sessions view, labelled by what it really measures
- [ ] Correlation ID on run detail, with a configurable trace link
- [ ] Dashboard tiles link to their filtered lists

## Definition of done
- [ ] A stopped service shows as unhealthy in a real test
- [ ] Stuck-run rules are tested against seeded states
- [ ] Permission tests on every route; full test suites pass

## Do not
- Do not break the execution-plane network isolation
- Do not build alert delivery unless the owner names a channel
