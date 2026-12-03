---
name: build-access-page
description: Owner go-ahead 2026-12-02 - merge Configure > Users and Configure > Personas into one nav item "Access" (tabs People, Roles and permissions, Approval rule), old links redirect, and the word "Personas" becomes "Roles" on screen across the Console. Console only, display only.
---
<!-- File: SKILL.md. Build brief for build-access-page. Owner: "check if users nav and personas tab can be merged, I dont see any difference ... change the nav label access ... change personas to Roles" (2026-12-02). -->

# Build: Access page

## Why
These two pages both assign personas to users:
- **Configure → Users** (`features/admin/UsersPage.tsx`, Admin only): a list with email and status, and Assign or Revoke through `PersonaGrantDialog`.
- **Configure → Personas → "Users and personas"** (`features/admin/PersonasPage.tsx`, `PersonaUserGrid`): a grid with users as rows and personas as columns.

The owner wants one place.

## What the owner approved (2026-12-02)
1. **One Configure nav item, "Access",** replacing "Users" and "Personas" in `src/app/navConfig.tsx`.
   - Use a neutral people or shield icon from the shared icon set.
   - The item is visible to everyone signed in, just as Personas is today.
   - The People tab's Admin-only parts are gated as below.
2. **Three tabs,** held in the URL (`?tab=people|roles|approvals`):
   - **People:**
     - the user × role grid (today's `PersonaUserGrid`), with search and paging;
     - Email and Status columns shown only to callers with `personas.manage`, because email stays visible only to Admins;
     - clicking a cell assigns a role, or removes it after a confirmation, exactly as now: the same 403 and last-Admin 409 messages, and the cell keeps its state on failure;
     - non-Admins see the grid read-only.
     - Anything the Users page offers that the grid lacks moves into the People tab, for example user status, or archived or disabled users if shown today. Nothing is lost.
   - **Roles and permissions:** today's `PersonaPermissionGrid`, read-only.
   - **Approval rule:** today's `ApprovalRulePanel` (Admin-only switch, everyone sees the state).
3. **Old links redirect:**
   - `/users` goes to `/access?tab=people`;
   - `/personas` goes to `/access?tab=people`, and `/personas?tab=permissions` to `/access?tab=roles`;
   - `/personas?tab=approvals` goes to `/access?tab=approvals`;
   - `/help/personas` and `/help/users` go to the merged help page.
4. **"Personas" becomes "Roles" on screen across the whole Console:**
   - page titles, tab labels, column headers, buttons, dialogs, empty states, error messages, tooltips, aria labels, the help pages, and the Getting Started content;
   - for example "Assign persona" becomes "Assign role", and "Personas and permissions" becomes "Roles and permissions".
   - **Do not rename** code identifiers, file names, API routes or fields, permission codes (`personas.manage` stays), test ids, or server error codes. Only user-visible text changes.
   - Server messages that say "persona" may be mapped to plain words where the Console already maps codes; otherwise leave them.
5. **Help:** one "Access" help page under `frontend/console/src/features/help/content/` that merges the Users and Personas pages, uses "roles" throughout, and covers the Approval rule. Update help links and the help index.

## Data, not code
No new lists. Roles, permissions and users all come from the server as today.

## Out of scope
- Any back-end change, and any change to who can do what.
- Renaming the database or API "persona" terms.
- New features on the grid.

## Tests (vitest, beside the files)
- The nav shows one "Access" item and no Users or Personas item.
- The tabs follow `?tab=`.
- Email and Status show only with `personas.manage`; non-Admins get a read-only grid.
- Assign and remove still work, with their confirmation and error messages.
- Every old link redirects as listed.
- A sweep test that no visible "Persona" or "persona" text remains in the rendered Access page, the nav or the help index. Keep a small explicit allow-list if anything must stay.
- Update every existing test that asserted the old wording.

## Rules
- Follow CLAUDE.md:
  - header and doc comments with "Steps:";
  - no AI mention and no Co-Authored-By in commits;
  - never push, never merge.
- If a tool call is refused, stop and report it.
- **Isolation:**
  - worktree `C:\wt\access`, branch `feat/access-page` from master after the build-simple-approvals merge, Console dev port 5193 if needed;
  - never 5000, 5173-5180, 5190-5192, 8443, 8800, 8843, 8844 or 66xx.
- **No agent screenshots.** Run `npm ci` in the worktree, run vitest from an upper-case `C:\` path, and revert any change to `public/mockServiceWorker.js`.
- **Memory is tight:** one test process at a time.
- **Suites at merge:** the full Console suite and `npm run build`.
- **Reviews:** QA (permission gating of email, redirects, no lost Users-page function). At most 2 revision cycles.
- **Docs:** `docs/platform-status.md`, `docs/implementation-log.md` (marked NOT YET MERGED), and update CLAUDE.md's Console nav line ("Configure: ... Access (people, roles, approval rule) ...") on the branch.
- Expected size: about half a builder-day.
