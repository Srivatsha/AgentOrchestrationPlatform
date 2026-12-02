---
name: build-simple-approvals
description: Owner go-ahead 2026-12-02 ("just 1 person approval", answer "Both") - one approval per item by any one other person (connections, project links, tools, agents, promotion), the extra third-person rules removed (tool author blocked from agents, draft contributors blocked), a connection's first project link approved in the same step, and a tenant setting "Require a second person" (default on) that an admin can turn off to allow audited self-approval.
---
<!-- File: SKILL.md. Build brief for build-simple-approvals. Owner decision recorded 2026-12-02 after testing showed only Maya Approver could publish anything. -->

# Build: simple approvals

## Why
- **What the owner saw in testing:** Alice made a connection, and the wizard wrote its draft tools under her name. A dev user added the tools to an agent. After that, only Maya Approver could approve or publish anything.
- **The three causes:**
  - `MakerCheckerRule.IsPublisherAuthoredToolViolation` (in `AgentCatalogWriter.cs`, around line 221): the author of a tool that writes or uses a login can never publish any agent that pins that tool.
  - The connection approval excludes contributors (`ConnectionDraftContributors`, `DefinitionDraftContributors`, triggers 50494 and 50495).
  - Each object has its own separate approval.
- **The owner wants:**
  1. one approval per item, by any one other person, never three people;
  2. a per-tenant switch to allow self-approval.

## What the owner approved (pre-start summary, 2026-12-02)
1. **One rule.**
   - One shared check, "may this person approve this item?", used everywhere:
     - connection approval (`ConnectionApprovalService`, `ConnectionService`, `ConnectorDefinitionService`);
     - project link approval (`ProjectConnectionLinkService`, `SqlProjectConnectionLinkStore`);
     - tool publish (`ToolCatalogWriter`);
     - agent publish (`AgentCatalogWriter`), including the 17a capability write and secure-text rule;
     - promotion (`EfPromotionService`, `EfPromotionPolicyProvider`).
   - **The rule:** the approver must not be the maker of this item, meaning the submitter, requester or version author.
   - **Removed:** the contributor exclusion, and the "authored a pinned tool, so cannot publish the agent" rule.
   - Whether an item needs a second person at all stays as it is today. For example, a read-only tool with no login needs none.
2. **Tenant setting "Require a second person".**
   - Default **on** for every tenant.
   - Stored as tenant settings data, using the existing tenant settings component (`build-tenant-settings`).
   - Only a tenant Admin can change it, and every change is audited.
   - **When off,** the maker may approve or publish their own item. Each such action writes the normal audit record with an attribute or outcome reason marking it "self-approved".
   - **Promotion:** fold the existing per-tenant `TenantPromotionPolicyRecord.RequireMakerChecker` into this one setting. Migrate its current value safely: if either the old value or the new default says "require", require. One place to look.
3. **Connection and first link in one step.**
   - In the Add connection wizard, the maker may choose a project to link the connection to, picking the login and data scope just as the link request does today. That creates a Pending link revision tied to the connection submission.
   - The connection approval view shows the pending link, and one Approve activates the connection and approves that link revision in one transaction.
   - Withdrawing or superseding the submission also withdraws the tied link revision.
   - The link still goes through `IProjectAccessPolicy` and the project-admin rule for requesting.
4. **Database triggers.**
   - Today the SQL triggers enforce maker-checker for connections, definitions, links and agents or tools; find every one (migrations 0033, 0034, 0045, 0054, 0062, 0069, 0082).
   - Update them so that:
     - they enforce only "approver is not the maker";
     - they read the tenant setting, and allow the maker when it is off;
     - they no longer apply the contributor rule.
   - Use a new migration with the next free number when you finish (the last is 0084). Never edit an applied migration. The contributor tables may stay, for history and display.
5. **Console.**
   - **Tenant settings:** a "Require a second person" toggle, Admin only, with a plain explanation. A confirmation asks before turning it off, because it is a destructive or security change.
   - **Approve and Publish buttons:** when self-approval is allowed, the maker sees them. After a self-approval, the item shows "Approved by you (a second person is not required in this tenant)".
   - **Error text:** remove the contributor and tool-author wording.
   - **Connection wizard:** an optional "Link to a project" step on Review, and the approval panel shows the link.
   - **Help:** update the pages under `frontend/console/src/features/help/content/` (approvals or publishing, connections, tenant settings).

## Data, not code
- The setting is a tenant settings row; there is no C# constant default other than the migration's seed of "on".
- The rule is code in one place, plus the matching triggers.

## Out of scope
- Human approval steps inside workflow runs (approvals HITL).
- Persona or permission changes: who holds `connectors.publish`, `tools.publish`, `agents.publish` and promotion stays as it is.
- Stopping the wizard from creating SQL draft tools (a separate follow-up).
- Read-only SQL rules, secrets and credential delivery: all unchanged.

## Tests
- **The shared rule:**
  - maker refused while the setting is on;
  - maker allowed while it is off, with the audit marked self-approved;
  - any other person with the right is allowed.
- **Third-person rules are gone:**
  - a contributor who is not the maker can approve a connection;
  - a tool's author can publish an agent pinning that tool, if they are not the agent version's author;
  - the owner's exact scenario passes with two people: Alice makes the connection and Maya approves; a dev user authors the agent and Alice publishes.
- **Triggers:** a direct SQL activation by the maker is refused when the setting is on and allowed when it is off. Run through the store, never hand-written DML in tests beyond the existing test patterns.
- **The setting:** only a tenant Admin can change it; every change is audited.
- **Connection and first link:** approved in one transaction; withdraw or supersede withdraws the link; the link request still needs project admin and project access.
- **Promotion:** follows the setting; the old policy value is migrated.
- **Console:** vitest for the toggle (with its confirmation), the self-approved note, the wizard link step and the approval panel link.
- **Test data:** fixed test data only. Tests that change the tenant setting hold `LockAsync` on Test Settings and restore it in `finally`.

## Rules
- Follow CLAUDE.md:
  - OwnerTest only; apply the new migration to OwnerTest with the migration tool and `--connection-string`;
  - header and doc comments with "Steps:"; NLog only; audit through `IAuditWriter`;
  - no AI mention and no Co-Authored-By in commits;
  - never push, never merge;
  - no hand-written DML or DDL against any database.
- If a tool call is refused, stop and report it; never work around it.
- **Isolation:**
  - worktree `C:\wt\appr`, branch `feat/simple-approvals` from master (577270f2 or later), test Console port 5192 if needed;
  - never 5000, 5173-5180, 5190, 5191, 8443, 8800, 8844 or 66xx; 8843 only for the full AgentRunner suite, one run at a time.
- **Memory is tight (16 GB):** one heavy build or test at a time; `MSBUILDDISABLENODEREUSE=1`, `-nodeReuse:false`, and `dotnet build-server shutdown` after each.
- **Suites at merge:**
  - the full AgentRunner suite (it resolves approvals end to end);
  - AgentCatalog, PlatformApi, WorkflowRegistry (promotion), and the tenant settings component's tests;
  - the Console suite and `npm run build`.
- **Reviews:** Security (mandatory: publish rules, triggers, audit, setting change rights) and QA. At most 2 revision cycles.
- **Docs:** `docs/platform-status.md`, `docs/implementation-log.md` (marked NOT YET MERGED), the help pages, and `docs/audit.md` for the self-approved marker.
- Expected size: about 2 builder-days.
