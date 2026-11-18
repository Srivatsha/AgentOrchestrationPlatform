---
name: build-user-docs
description: Tier 8 — an in-app documentation section (/help) with a user guide for every Console area, written as Markdown in the repo, and the header Help and footer Docs links pointed at it.
---

# Build: User Docs

## Tier & dependencies
- Tier: 8
- Depends on: `build-console-design-system`, `build-console-permission-gating`
- Blocks: nothing currently planned

## Source of truth
- Owner request, 2026-11-08: "I don't have a docs URL, it should be created."
- `docs/platform-status.md`: what each area actually does today. The guide must match it, never the plan.
- `frontend/console/src/app/navConfig.tsx`: the nav groups the guide follows

## Decision
- **Where the docs live:** inside the Console, so there is no separate hosting. The owner has no Azure, and the deployment target is undecided.
- **Format:** Markdown in the repo, rendered by the Console.
- **Links:** the header Help and footer Docs links point at `/help` by default. `VITE_DOCS_URL` can still override this later if an external docs site is ever hosted.

## Deliverables
- [ ] **Docs section:** a `/help` route, available to any signed-in user. It has a left table of contents that follows the nav groups, a search over titles and headings, deep links to sections (`/help/runs#cancel`), and print-friendly styling. Use the design-system components and tokens.
- [ ] **Content as Markdown:** files in `frontend/console/src/features/help/` (or `docs/user-guide/`, with the build copying them), rendered with one small, well-known Markdown renderer. Raw HTML in content is not rendered.
- [ ] **User guide pages**, each written for the person using that area, with what it is for, step-by-step tasks, and what each status or message means:
  - Getting started: sign-in, personas and what each can do, tenants and projects.
  - Workflow Studio: build, validate, simulate, AI chat, Test run, Save version.
  - Release > Environments: what is live, versions, promote, roll back, triggers, maker-checker.
  - Execution > Runs: list, filters, run detail, cancel, run again.
  - Execution > Approvals: inbox, review, approve or reject (reject ends the run Cancelled), already resolved.
  - Execution > Queues: add items, statuses, retries, Abandoned, re-queue.
  - Configure > Projects, Assets (credential assets hold pointers, never secrets) and Personas.
  - Dashboard: what each card counts and over which window.
  - Glossary: run statuses, approval statuses, queue statuses and permissions.
- [ ] **Contextual help:** each page header gets a small "?" link to its guide section.
- [ ] **Links:** the header Help, footer Docs and `.env.development` default point at `/help`. `VITE_DOCS_URL` overrides the link only when set.
- [ ] **Contributor note:** a short "How to update the docs" page, and a line in `CLAUDE.md`'s status-docs rule: a chunk that changes user-visible behaviour updates its guide page.
- [ ] **Status docs:** update the Console section of `docs/platform-status.md`, and add an entry to `docs/implementation-log.md`.

## Definition of done
- [ ] **Guide matches the product:** every guide page is checked against `docs/platform-status.md`, with no feature described that does not exist. The Architect spot-checks five claims against the code.
- [ ] **Component tests:** table of contents, search, deep link, the "?" links, and raw HTML in Markdown not being rendered.
- [ ] **Link test:** the Help and Docs links resolve to `/help` with no `VITE_DOCS_URL`, and to the override when it is set.
- [ ] **Builds and tests pass:** `npm run build` and the full Console suite, run from `frontend/console`.

## Do not
- Do not document planned features as available. Mark "coming later" only where the owner has approved the chunk.
- Do not put secrets, real tenant IDs or internal hostnames in examples.
- Do not add a separate docs site or hosting.
