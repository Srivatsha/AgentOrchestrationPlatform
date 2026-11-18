---
name: build-connector-operations-catalog
description: Tier 10 — connector capabilities at the level of operations (Click, Type into, Get text, Extract table and so on), honestly marked Available or Planned, used by the tool editor, plus a node type reference in Workflow Studio with a guide to adding node types and connector operations.
---

# Build: Connector Operations Catalog and Node Type Reference

## Tier & dependencies
- Tier: 10
- Security depth: **threat note** (operation metadata and credential scope hints only; Planned operations must never run).
- Depends on: `build-library-console` (Agent Hub, merged `87b0971`), `build-agent-toolkit`, `build-agent-catalog`
- Runs before `build-agent-sharing` (both touch the Agent Hub catalog screens; don't run them in parallel).
- Run by the **Frontend Architect**. Builders: **Data Dev** (schema and seed), **Backend Dev** (catalog API, tool-editor validation, node type endpoint), **UI Dev** (Agent Hub and Studio). **Security Engineer** and **QA Engineer** review.

## Source of truth: owner feedback on Agent Hub, 2026-11-14
- "Need to definitely enhance Connector Capabilities a lot." Browser Automation shows only three capabilities (FileUpload, ScreenRecording, Screenshot). It should list the browser operations a developer expects, in the spirit of UiPath's UI Automation activities: click, type into, read and extract table data and so on.
- "Node types: if it's not editable in Agent Hub, it should be available in Studio for users and developers to know what is available and how those types can be expanded."

## Current state (master `87b0971`)
- `connectors.ConnectorRegistry` (type, display name, version) and `connectors.ConnectorCapabilities` (connector, capability tag) from migration 0008. `ConnectorCapabilityKind` covers Screenshot, ScreenRecording and FileUpload. These are coarse platform features, not operations.
- `DevSeed/0002_DevConnectorRegistry.sql` seeds four connectors: HttpApi, BrowserAutomation, Mainframe3270 and Slack. **Only `HttpApi` has a runtime** (`AgentToolkit.Infrastructure/ExternalServices/HttpApiConnector.cs`, `HttpApiToolMapper` in the Runner, with the outbound allow-list). The other three are catalog rows with no implementation.
- Agent Hub's Connectors tab is read-only (type, name, version, capability tags). The tool editor picks a connector and takes a free-form input schema. Node types are built from the Studio node registry (`frontend/console/src/features/studio/...`) and are read-only, with no server source.
- Actually building browser, mainframe or Slack runtimes is `build-connector-expansion` (Tier 12, waits for an owner discussion). This chunk doesn't build them.

## Reference: browser operation set
UiPath's modern UI Automation index (docs.uipath.com, `ui-automation-modern-activities`, read 2026-11-14) lists about 50 activities. Use it as a checklist of what developers expect. Write our own names, descriptions and schemas; never copy their text. Grouping:
- **Browser session:** open or attach to a browser (URL, browser, incognito, open and close behaviour, input mode), navigate to URL, back, forward, refresh, close tab, get URL, handle a browser dialog (alert, confirm, prompt), file picker (upload), get or set browser data (cookies and storage, marked sensitive), window operation, set focus.
- **Element interaction:** click (target, click type single/double/down/up, mouse button, key modifiers, input mode, verify outcome, timeout), type into (target, text **or a secure text reference to a credential scope, never a literal secret**, clear field, click before typing, input mode, timeout), set text, hover, check/uncheck, select item, keyboard shortcut, drag and drop, mouse scroll.
- **Reading and extraction:** get text (scraping method, ignore hidden text), get attribute, extract table data (columns, pagination, maximum rows), find elements, for-each element, take screenshot, OCR text.
- **Synchronization:** check element state (wait for appear, disappear or window inactive; timeout; result), element exists, wait for page load (none, interactive or complete) as a common option.
- **High risk, flag clearly:** inject JavaScript, set browser data, block user input. If listed at all, mark them Planned and high risk.
- **Common target model:** strict selector, fuzzy selector, anchor and offset, image or computer vision, with a timeout and "wait for page load" on every element operation.

## Deliverables
1. **Operations model** (Data Dev, next free migration): `connectors.ConnectorOperations`:
   - fields: connector, operation key, display name, category, description, input schema (JSON Schema), output schema, side effect (Read or Write), credential scope hint (optional), risk (Normal or High), status (**Available** = has a runtime, **Planned** = described only), minimum connector version;
   - unique (connector, operation key);
   - keep `ConnectorCapabilities` and show it as "Platform features".
2. **Seed** (schema migration for the catalog rows, not DevSeed, so every environment has them):
   - HttpApi operations actually supported (request with method, path, query, headers and body per `HttpApiToolMapper`): **Available**.
   - The full browser set above: **Planned**.
   - A starter set for Slack (post message, upload file): **Planned**. **No Mainframe3270** (owner, 2026-11-15: skipped, no mainframe to validate against); remove its DevSeed row.
3. **Catalog API** (Backend Dev):
   - `GET /api/v1/connectors` with counts;
   - `GET /api/v1/connectors/{type}/operations` with category, status and search;
   - user principal, `agents.view`; route-enumeration test updated.
4. **Tools follow operations:**
   - a tool version may name a connector operation; the editor pre-fills the input schema from it;
   - saving a draft, publishing or promoting a tool on a **Planned** operation is refused (`OPERATION_NOT_AVAILABLE`), and the run refuses it too;
   - existing HttpApi tools keep working (migrate them to the request operation, or treat a missing operation as HttpApi request).
5. **Agent Hub Connectors tab:**
   - a connector detail view with operations grouped by category;
   - Available and Planned badges, and a High-risk badge;
   - search, and the input and output schema shown in the shared code viewer;
   - a Platform features section.
6. **Node types, one source of truth:**
   - a server descriptor list (`GET /api/v1/node-types`): type key, display name, category, description, properties (name, type, required, bindable, description), outputs, retry and failure behaviour, limits, and an example;
   - built from the registered node executors plus their metadata;
   - a test fails if a registered executor has no descriptor, or if Studio's registry and the server list disagree.
7. **Studio node type reference:**
   - a "Node types" reference in Workflow Studio, from the palette (info on each node) and as a panel or page, searchable, showing each type's properties, outputs, behaviour and example;
   - Agent Hub's Node types tab reads the same source.
8. **How to extend:**
   - `docs/extending-node-types-and-connectors.md` for developers: add a node executor (interface, registration, descriptor, Studio registry entry, validation, promotion gate, replay-safe rules, tests) and add a connector operation (catalog row, runtime, allow-list and credential scope, status Available, tests);
   - a short help page linked from the Studio reference and Agent Hub.
9. Help pages for Connectors and node types updated; spec §21 Console section and the connector section amended.

## Definition of done
- Real-database tests: operation catalog seed and queries, tenant isolation where relevant, Planned refusal at draft save, publish, promotion and run, the HttpApi backward compatibility, and node-type descriptor parity with registered executors.
- Console tests: connector detail, badges, search, empty, error and 403 states; Studio reference opens from the palette.
- No literal secret can be entered as a "type into" value (secure text is a credential scope reference only).
- Full backend and Console suites pass; `npm run build`; Security Engineer threat note and sign-off; QA review.

## Do not
- Do not build browser, mainframe or Slack runtimes (Tier 12, `build-connector-expansion`).
- Do not mark an operation Available without a runtime and a test that executes it.
- Do not copy UiPath names, descriptions or documentation text; describe our own operations.
- Do not make node types editable at run time; extension is by code, following the guide.

## Isolation
- Branch `feat/connector-ops` from `master`, worktree `C:\wt\conn`, database `AgentPlatformConn`, ports 84xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Specialists in the foreground, one at a time.
- Status docs not edited on the branch; ready-to-paste blocks in the report.
