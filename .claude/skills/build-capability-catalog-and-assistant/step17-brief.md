# Step 17 design brief: capabilities, not per-connection tools (decision B)
Backend Architect (capabilities), 2026-11-29. Part 1 of build-capability-catalog-and-assistant. Read-only brief; three assumptions from code not verified further (agents.AgentVersionTools join shape; browser operations are Builtin per migration 0056; Relational operation keys live in the connection's definition).

## 1. Terms
- Connector operation: one engine action in connectors.ConnectorOperations (browser click, SQL readTable); only Available ones usable.
- Tool: published, versioned, pins one connection + one operation + fixed parameters; one tool per connection per operation today.
- Capability (new): platform-owned action set that exists once; an agent version declares "may use Browser on Vendor Portal"; the Runner turns it into model-visible actions; the model never names or sees a connection. Code-registered (key, engine, operation keys, side-effect class, action descriptions). Tools stay for per-system operations (HTTP, mailbox).
Part 1: Browser (open, navigate, click, type, read, extract_table; optional builder-fixed secure text; auto close) and Sql (describe, readTable, approvedQuery; read-only).
extract_table upgrade: ARIA/div grids (role=grid, ag-Grid, Kendo), merged cells, virtualized grids (scroll until no new rows, caps apply), open shadow DOM; canvas grids out of scope; output untrusted.

## 2. Declaring and limiting
New rows per agent version: (AgentVersionId, CapabilityKey, ConnectionId, AllowedOperations). Checked at save, publish and by trigger: same tenant, Active, right engine; operations Available; immutable once Published; a declared write operation (click, type) needs second-person publish.
Run time gates: Harness offers only declared actions (no connection/host parameter); Runner link gate (project linked, operation in the link's Selected list); engine rules (egress, revision binding, SQL validator, rollback); Broker ProjectLinkPolicy per lease.
Agent Hub: a Capabilities section beside Tools (pick capability, connection, operations; read-only ones by default; link status warning). Studio: agent step lists "Can use: Browser on Vendor Portal"; validate warns when the project is not linked; no new step type.

## 3. Assistant by name (Console)
Model sees names, types, status only: work queues, agents (+ version label), tools, approved connections (name, engine), asset names and types. Never ids, other projects, values, vault names, SQL text, hosts, logins, unapproved connections. The model returns names; the Console resolves exactly one match in the project's own lists or refuses with a plain message; Apply stays the user's. Built from the pickers' existing reads (no new endpoint recommended). Names treated as untrusted text (capped, delimited, injection fixture). Tests: queue chosen by name; foreign project's queue refused.

## 4. Data and compatibility
One table agents.AgentVersionCapabilities (+ ref.CapabilityCodes), immutable-when-Published trigger; one migration at the next free number. No change to connectors.*, links or Broker. Registry in code with a test that every operation key exists and is Available. Existing per-connection tools kept, labelled older style, draft-only "Replace with a capability" helper; no auto-migration; pinned versions unchanged; tools and capabilities may mix. Part 1 read route /api/v1/capability-types (leaves /api/v1/capabilities for part 2).

## 5. Security
Credential flow unchanged; secure text never in arguments, outputs or logs. Page text, cells and query results untrusted; no result can add or widen a capability; navigation stays inside egress rules. Injection fixtures: page, grid cell, query result, asset/queue name. Audit adds a capability attribute to browser.* / relational.* events. SQL stays read-only. Security Engineer threat note and QA mandatory.

## 6. Chunks (builder-days)
| Chunk | What | Size | Depends |
|---|---|---|---|
| 17a | registry, AgentVersionCapabilities migration, save/publish validation, maker-checker, capability-types read | ~1.5 | none |
| 17b | Harness/Runner exposure, link gate and audit reuse, Browser and Sql adapters, real end-to-end tests | ~2 | 17a |
| 17c | extract_table upgrade with live fixtures on a local test site | ~2 | none |
| 17d | Agent Hub Capabilities section, Studio panel and warning, help | ~1.5 | 17a contract |
| 17e | assistant context by name, resolve or refuse, injection fixtures | ~1 | none |
17c and 17e can run alongside anything; 17b and 17d overlap once 17a's API is frozen. Recommended order 17e, 17c, 17a, 17b, 17d; about 8 builder-days.

## Owner questions (recommendation)
1. Fixed connection per declaration, or a slot filled per project? [fixed in part 1]
2. Convert existing per-connection tools? [no; label older style, draft-only replace helper]
3. Write operations (click, type) need second-person publish? [yes]
4. Secure text (typing a login) in part 1? [yes, builder-fixed field only, never model-chosen; closest security look]
5. What does the model see of approved SQL queries? [names and descriptions only, never SQL text]
6. More than one connection per capability in one agent? [one per capability per version; two builder-named aliases if needed]
7. Assistant context Console-only or a new server read? [Console-only]
