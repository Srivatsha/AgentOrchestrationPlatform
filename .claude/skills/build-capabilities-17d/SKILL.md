---
name: build-capabilities-17d
description: Queue step 17d (owner go-ahead 2026-12-02 on the pre-start summary; mockup approved 2026-12-02) - the capability screens. Agent Hub "Capabilities and tools" tab with an Add a capability dialog and a draft-only "Replace with a capability" helper for older per-connection tools; Workflow Studio agent step "Can use" list with a missing-link warning and a matching validate warning; help pages. Console only, every list from the server.
---
<!-- File: SKILL.md. Build brief for step 17d, the capability screens (decision B). Design: .claude/skills/build-capability-catalog-and-assistant/step17-brief.md. Back end: build-capabilities-17a (005c9714) and build-capabilities-17b (5a145761), both merged. Mockup: https://claude.ai/artifact/C2rVqJUFGVaFiifbQQ1u3U (approved 2026-12-02). -->

# Build: capabilities 17d (screens)

## Read first
- The mockup above: the Main view, the Add a capability dialog and the Studio panel.
  - If the artifact can't be read, the owner-approved content is listed under "What the owner approved" below.
- `.claude/skills/build-capability-catalog-and-assistant/step17-brief.md` §2 (Agent Hub and Studio), plus the 17a and 17b briefs.
- The back-end contract:
  - `GET /api/v1/capability-types` (capability types, operations, read or write, enabled, availability, secure text support);
  - the agent version create, update and read endpoints carrying `capabilities: [{capabilityKey, connectionId, allowedOperations[], secureTextAssetName?}]`;
  - the refusal codes from `CapabilityDeclarationService`;
  - the existing project link reads (build-project-connections).
- `docs/platform-status.md`, the sections on agent version capabilities and capabilities in runs. They include the owner decisions that a turned-off operation is not offered even in published versions, and that capabilities use the newest published definition.
- CLAUDE.md and `.claude/agent-working-rules.md`. In the Console: `src/features/agent-hub`, `src/features/studio`, `src/shared/ui` and the help content.

## What the owner approved (pre-start summary, 2026-12-02)
1. **Agent Hub, agent version page: a "Capabilities and tools" tab.**
   - **Capabilities table:** capability, connection, allowed operations, a read or write label, and secure text.
   - **Second-person notice:** "A second person must publish this version" when any write operation or secure text is declared.
   - **Older style tools:** listed below the table with a "Replace with a capability" action. It changes the draft only and never publishes. It pre-fills an Add a capability dialog from the tool's connection and operation, then removes the tool from the draft when the user saves.
2. **Add a capability dialog.**
   - Steps: capability, then a connection of the matching engine (connections the caller can see), then operations.
   - Read operations are ticked by default; write operations are labelled and unticked.
   - Browser only: an optional secure text login picked from Credential assets. Show it only where the capability supports secure text, and only together with type text.
   - Calculate has no connection.
   - One connection per capability: disable adding a second one; the server enforces it too.
3. **Workflow Studio, agent step panel: a "Can use" list.** For example, "Browser on Vendor Portal", "SQL on DemoLab ERP", "Calculate".
   - When the running project has no approved link to the connection, show a warning: "This project has no approved link to <connection>", with a "Link it in Projects" link.
   - The Studio validate step shows the same warning. It's a warning, not an error, unless the server's publish rule says otherwise. Studio and the server must agree exactly.
4. **Help.** Update the Agent Hub and Workflow Studio help pages (`frontend/console/src/features/help/content/`).

## Data, not code (owner standing rule, 2026-12-02)
- **From the server, never a TypeScript list:**
  - every capability name, operation, description, read or write label, enabled state and availability, from `/api/v1/capability-types`;
  - connection lists and link status, from existing routes.
- **Code keeps only:**
  - the components;
  - an icon per engine, with a neutral fallback icon for an unknown engine;
  - the mapping of refusal codes to plain messages, falling back to the server's message.
- **Turned-off operations:** a turned-off operation is not offered for new picks. If a version already holds one, it's shown marked "turned off". A capability that isn't available is shown greyed out with the reason.

## Scope
1. The tab, dialog, table and replace helper in Agent Hub, wired to the existing routes. Save errors appear next to the field they belong to.
2. The Studio agent step "Can use" list and its link warning. The validate warning reuses the same link-status source.
3. Plain words throughout, in the style of build-console-polish. Show no ids, hosts, vault names or SQL text.
4. **No back-end change expected.**
   - If link status for a connection can't be read from existing routes, add the smallest read route in the Platform API.
   - That route must go through `IProjectAccessPolicy` and be audited like the other reads.
   - Say so in your report.
5. Docs: `docs/platform-status.md`, `docs/implementation-log.md` (marked NOT YET MERGED) and the help pages.

## Out of scope
- Automatic conversion of tools.
- Several connections per capability.
- Any run-time change.
- The assistant (17e, done).

## Tests (vitest, beside the files)
- **The tab:**
  - it renders from a mocked `/capability-types`, with no hard-coded operation names in the components;
  - the read or write labels;
  - the second-person notice;
  - a turned-off operation;
  - a capability that isn't available.
- **The dialog:**
  - the engine filter for connections;
  - read operations are the default;
  - secure text only for browser, only with type text;
  - Calculate has no connection;
  - the second connection is blocked;
  - server refusals are shown.
- **The replace helper:** it only changes the draft, never calls publish, and removes the tool on save.
- **Studio:**
  - the Can use list;
  - the missing-link warning and its link;
  - the validate warning matches.
- **Accessibility:** dialog focus and labels.

## Rules
- Follow CLAUDE.md:
  - header and doc comments with "Steps:";
  - no AI mention and no Co-Authored-By in commits;
  - never push, never merge.
- If a tool call is refused, stop and report it; never work around it.
- **Isolation:**
  - worktree `C:\wt\capui`, branch `feat/capabilities-17d`, Console dev port 5191 if needed;
  - never 5000, 5173-5180, 5190, 8443, 8800, 8843, 8844 or 66xx.
  - **No agent screenshots:** the owner tests the screens.
- Run `npm ci` in the worktree, and run vitest from an upper-case `C:\` path. Revert any `npm ci` change to `public/mockServiceWorker.js`.
- **Memory is tight:** one build or test process at a time. If any .NET build is needed, use `MSBUILDDISABLENODEREUSE=1` and run `dotnet build-server shutdown` afterwards.
- **Suites at merge:** the full Console suite (vitest) and `npm run build`. If a back-end route was added, add its test project and the PlatformApi tests.
- **Reviews:** QA (dialog rules, replace helper never publishes, Studio and server agree). Add Security only if a back-end route is added.
- At most 2 revision cycles. Expected size: about 1.5 builder-days.
