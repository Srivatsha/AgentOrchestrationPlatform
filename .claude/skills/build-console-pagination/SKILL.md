---
name: build-console-pagination
description: Tier 10 (lean) — one shared pager on every Console grid; server-side paging for lists that grow (approvals, users, assets, project members, agents and tools), client-side for small fixed lists.
---

# Build: Console Pagination (lean)

## Tier & order
- Tier 10. **Order:** right after `build-workflow-names-per-project` and `build-connector-framework` merge (they touch the same tables), before `build-repo-restructure`.
- Security depth: **none** (paging of data the caller can already see; existing access rules unchanged).
- **Lean mode (owner, 2026-11-18: reduce token use, finish quickly):**
  - the **Frontend Architect** reviews the work itself (no separate QA agent);
  - **one builder session** (UI Dev, doing the small server changes too);
  - **at most one revision cycle**;
  - no exploratory work beyond this brief.

## Decision: mixed paging (owner, 2026-11-18)
1. **Shared pager component**, `frontend/console/src/components/ui/Pager.tsx`:
   - page size 25, 50 or 100 (default 25);
   - "Showing 1–25 of 340";
   - first, previous, next and last buttons;
   - state held in the URL (`page`, `pageSize`), so Back works;
   - resets to page 1 when a filter changes;
   - accessible (a nav landmark and labelled buttons).
2. **Server-side paging** (add `page` and `pageSize` query parameters, `pageSize` capped at 100, and return `{ items, totalCount, page, pageSize }` in the same shape the queue items API already uses), for lists that grow:

   | List | Route |
   |---|---|
   | Approvals, pending and resolved | `GET /api/v1/approvals` |
   | Users | `GET /api/v1/admin/users` |
   | Assets | assets list route |
   | Project members | `GET /api/v1/projects/{id}/members` |
   | Agents and tools | `GET /api/v1/agents`, `GET /api/v1/tools` |

   Keep the existing filters; order by a stable key; membership and permission filtering stay applied before counting (no total leaks across projects). Backward compatible: no `page` means the first page with the default size.
3. **Client-side paging** with the same Pager over data already loaded, for small fixed lists:
   - connector operations;
   - node types;
   - persona holders;
   - model routes and usage;
   - Environments;
   - the Studio workflow list;
   - any other grid not listed in 2.
4. **Already paged:** the run list (cursor) and queue items. Switch their controls to the shared Pager look; leave their APIs unchanged.

## Definition of done
- Pager unit tests.
- One test per server-paged route: first and second page, total count, cap at 100, membership filtering before count.
- Each paged grid shows the Pager.
- Console vitest (upper-case `C:\` path), `npm run build`, and the Gateway and Approvals suites for the touched routes pass.
- Help pages that describe lists mention paging only where useful (one line).

## Do not
- No new endpoints, sorting UI or infinite scroll.
- **No new third-party library** (owner, 2026-11-18): the Pager is hand-built on the shared UI components. Column sort, filters and hide-columns are parked; don't add them.
- No changes beyond the lists named here.

## Isolation
- Branch `feat/pagination`, worktree `C:\wt\paging`, database `AgentPlatformPaging`, ports 73xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string` (no migration expected).
