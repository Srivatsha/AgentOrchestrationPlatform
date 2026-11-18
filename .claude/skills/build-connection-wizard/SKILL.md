---
name: build-connection-wizard
description: Tier 10 — one "Add connection" wizard for every connector type (Type, Details, Test, Discover, Review): definitions are generated behind the scenes from Discover choices and shown only as an Advanced view; one approval per connection; REST gets "from a sample request" and import by URL; data engines plug in their form and discovery step.
---

# Build: Connection Wizard

## Tier & order
- Tier 10. **Order:** after `build-connector-credentials` (Test and Discover need real credentials), before the data engines, which plug into it.
- Security depth: **threat note** (the sample-request probe and import by URL make outbound calls: Runner only, outbound rules, no redirects; one approval still requires a second person).
- Run by the **Frontend Architect**. Builders: **UI Dev**, **Backend Dev**. **Security Engineer** and **QA Engineer**. At most two revision cycles.

## Source of truth: owner decision, 2026-11-18
- The Definitions-then-Connections flow (create, version and publish a definition, then create and activate a connection) "feels too complicated". The owner approved the wizard wireframes shown in conversation.
- **One "Add connection" flow for every type.** The definition is created behind the scenes from Discover choices, and is visible only under the connection's **Advanced** tab (definition JSON, versions, diff) for developers.
- **One approval per connection** (second person with `connectors.publish`), not one for the definition and another for the connection.

## Deliverables
1. **Wizard,** Agent Hub > Connections > **+ Add connection**: steps **① Type → ② Details → ③ Test → ④ Discover → ⑤ Review**.
   - **Type:** cards grouped as Databases (SQL Server, PostgreSQL, Oracle, MongoDB), Files and storage (Amazon S3, Azure Blob, Upload file) and Services (REST API, MCP server). A type whose engine isn't registered shows "Coming soon" and can't be chosen.
   - **Details:** a short per-type form (name, the type's fields, credential picked by name from the vault, read-only note). The form schema comes from the engine's registration, so each data engine adds its form without wizard code changes.
   - **Test:** a Runner job (existing test-connection worker) with a plain-language result.
   - **Discover:** a per-type discovery step from the engine. REST offers **From a sample request** (paste a URL; the Runner calls it once through the outbound rules, no redirects; proposes method, path, parameters and response shape), **Import a spec** (file, or **by URL**, fetched by the Runner under the allowed-hosts list) and **Add manually**. MCP lists the server's tools; storage lists folders and files; databases list tables, views and collections. All with tick boxes.
   - **Review:** a summary, "Generate tools for these (drafts)" (reusing the starter-agents "Generate tools" behaviour if present, otherwise create draft tools here), Save draft and Submit for approval.
2. **Behind the scenes:** the wizard creates or updates the connector definition and version plus the connection revision in one transaction, using the existing framework model, validator and maker-checker. **One approval** activates both: the second person approves the connection, which publishes its generated definition version.
3. **Connections list and detail:** list columns Name, Type, Target, Status, Tools; detail tabs Details, Readable items, Tools, Test, **Advanced** (definition JSON, versions, diff, export). The standalone **Definitions** screen moves under Advanced or is removed from the main nav of the Connectors tab.
4. **Engine plug-in contract:** a registered engine declares its Details form schema, its Test behaviour and its Discover provider. The REST engine ships with this chunk. The data engine chunks add theirs (update their briefs to say so).
5. Help pages: "Add a connection" (one page, a section per type) replacing the definition-first wording.
6. **Type icons** (owner, 2026-11-18): each type shows its recognisable product mark (SQL Server, PostgreSQL, Oracle, MongoDB, Amazon S3, Azure Blob, MCP) or a neutral icon (REST API as a plug, Upload as a file).
   - **Where used:** the Type cards, the Connections list and the connection detail.
   - **Files:** local SVGs in the Console. No icon library, nothing loaded from the internet.
   - **One registry:** each engine or provider declares an icon key; one file maps keys to SVGs, so replacing a logo is one change.
   - **Brand guidelines:** check each logo against its vendor's guidelines when it's added. Where use isn't permitted or is unclear, use a neutral icon (database cylinder, bucket, plug, node) with the product name.
   - **Accessibility:** icons are decorative (`aria-hidden`), with the name always shown as text; they work in light and dark themes.
   - **Report:** list each logo's source and the guideline checked.

## Definition of done
- Tests:
  - the wizard flow per step;
  - "Coming soon" types can't be chosen;
  - the sample-request probe obeys the outbound rules (blocked hosts, private addresses, redirects refused) and returns a proposal only;
  - import by URL is fetched by the Runner only;
  - one transaction creates definition, version and revision;
  - one approval by a second person activates both, and the author is refused;
  - the Advanced tab shows the generated definition;
  - existing definition-based connections and tools keep working.
- Full AgentRunner suite (merge rule) and touched suites; Console vitest; `npm run build`. Security Engineer threat note; QA review.

## Do not
- Do not build database, file or MCP engines here (their own chunks plug in).
- Do not add a third-party UI library.

## Isolation
- Branch `feat/connection-wizard`, worktree `C:\wt\wizard`, database `AgentPlatformWizard`, ports 70xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string`.
