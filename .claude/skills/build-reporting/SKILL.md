---
name: build-reporting
description: Tier 11 — a Reporting section: run trends, cost by workflow, project, and model, approval SLA, and CSV export.
---

# Build: Reporting

## Tier & dependencies
- Tier: 11
- Depends on: `build-platform-dashboard`, `build-run-status-sync`, `build-permission-enforcement`
- Blocks: nothing currently planned

## Source of truth
- `planning/data-model-specification.md`: `observability.CostLedger`
- `planning/component-technical-specification.md` §§19 and 23

## Deliverables
- [ ] Run trends by day and status
- [ ] Cost and tokens by workflow, project, and model
- [ ] Approval volume, median time, and SLA breaches
- [ ] Filters for project and time window, held in the URL
- [ ] CSV export of what each report shows

## Definition of done
- [ ] Each report is tested on seeded data against hand-computed values
- [ ] Two projects show zero leakage, and exports obey the same permissions and tenant scope
- [ ] CSV output is protected against spreadsheet formula injection
- [ ] Full test suites pass

## Do not
- Do not write to any table
- Do not include run payloads in exports
