---
name: build-console-permission-gating
description: Tier 8 — hides every remaining Console action the signed-in user cannot perform, and sets header and footer configuration defaults.
---

# Build: Console Permission Gating

## Tier & dependencies
- Tier: 8
- Depends on: `build-console-design-system`, `build-permission-enforcement`
- Blocks: `build-console-module-tests`

## Source of truth
- The `build-console-design-system` ledger row, owner decisions
- Owner decision 2026-11-08: hide the remaining action buttons by permission; dev defaults in `.env`, real values in CI
- `frontend/console/src/features/auth/permissions.ts` (`useHasPermission`)

## Deliverables
- [ ] **Hide actions without permission**, using `useHasPermission` and the server's permission codes:
  - New queue;
  - asset create, edit and delete;
  - project create, edit and archive;
  - persona assign and revoke.

  Use the same pattern as queue Add item, Re-queue and the Studio chat panel. Where a page then shows no actions at all, show a read-only note.
- [ ] **Permission matrix:** one place that maps each Console action to its permission code, so the mapping is reviewable in one file.
- [ ] **Configuration defaults:** commit dev defaults in `frontend/console/.env.development` (and update `.env.example`) for `VITE_ENVIRONMENT_NAME`, `VITE_APP_VERSION`, `VITE_APP_BUILD` and `VITE_DOCS_URL`. Have the CI pipeline set real values from the build (version from the tag or commit, build number, environment).
- [ ] **Status doc fix:** correct the Execution "Shared client" line in `docs/platform-status.md`. Studio's run panel no longer exists; Test run opens the run in Runs.
- [ ] **Status docs:** update the Console section of `docs/platform-status.md`, and add an entry to `docs/implementation-log.md`.

## Definition of done
- [ ] **Shown and hidden tests:** each action listed above has a component test for both states.
- [ ] **One permission source:** a grep finds no permission code string outside the matrix file and `auth/permissions.ts`.
- [ ] **Builds and tests pass:** `npm run build` and the full Console suite, run from `frontend/console` with `--root .`.

## Do not
- Do not change server permission rules. This chunk is UI only; the server still decides.
- Do not hard-code environment names or the version in source.
