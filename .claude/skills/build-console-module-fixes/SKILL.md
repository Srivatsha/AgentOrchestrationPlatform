---
name: build-console-module-fixes
description: Tier 8 — fixes the data and error bugs Architect Bishop found in the Console's Projects and Assets modules, and adds Assets edit.
---

# Build: Console Module Fixes

## Tier & dependencies
- Tier: 8
- Depends on: `build-spec-reconciliation`, `build-console-ui`
- Blocks: `build-queue-operations`, `build-project-scoping`, `build-console-module-tests`

## Source of truth
- Gaps G11–G14 in the `build-console-orchestrator-modules` ledger row
- `planning/component-technical-specification.md` §§1, 17, and 23

## Deliverables
- [ ] G12: delete with the row's own project, and give rows a key unique across scopes
- [ ] G13: show archive and delete failures as alerts, and ask for confirmation first
- [ ] G14: correct the Bool default; validate Integer, Json, and credential fields on the client
- [ ] G14: map invalid asset input to 400 on the server, not an unhandled exception
- [ ] G11: Assets edit, and creating an existing name no longer silently overwrites it

## Definition of done
- [ ] Each gap above has a test that fails against the old code
- [ ] A test proves a project asset's delete cannot touch a same-named tenant default
- [ ] Credential rows still expose no value or reveal control
- [ ] `npm run build` and the full test suites pass

## Do not
- Do not render a Credential-type value anywhere, including a dev view
- Do not add new design tokens without updating `frontend/design-tokens/tokens.css` first
