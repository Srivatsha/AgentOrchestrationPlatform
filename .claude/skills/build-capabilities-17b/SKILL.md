---
name: build-capabilities-17b
description: Queue step 17b (owner go-ahead 2026-12-02 on the pre-start summary) - agents use their declared capabilities in real runs. The Harness offers only declared actions (no connection parameter), the Runner routes them to the Browser, Sql and Calculate engines behind the existing project link gate, secure text is re-checked at run time, audit events gain a capability field, and real end-to-end tests run. No screens (17d), no migration expected, no orchestration change.
---
<!-- File: SKILL.md. Build brief for step 17b, the run-time half of capabilities (decision B). Design: .claude/skills/build-capability-catalog-and-assistant/step17-brief.md. Declarations: build-capabilities-17a (merged). -->

# Build: capabilities 17b (run-time exposure)

## Read first
- `.claude/skills/build-capability-catalog-and-assistant/step17-brief.md`: §1 terms, §2 run-time gates, §5 security, owner answers 1–7.
- `.claude/skills/build-capabilities-17a/SKILL.md` and its code:
  - `agents.AgentVersionCapabilities`;
  - `ref.CapabilityCodes` and `ref.CapabilityOperations` (migrations 0082 to 0084);
  - the cached capability catalog reader;
  - `CapabilityRegistry.HasAdapter`.
- How agent tools run today:
  - the Agent Harness tool list and tool-call limits (build-agent-tool-calling);
  - the Runner's tool dispatch;
  - the project link gate (build-project-connections: the project is linked, and the operation is in the link's Selected list);
  - the Browser engine, the Relational engine (approved queries) and the Expressions engine (build-calculate-step);
  - the Broker's ProjectLinkPolicy.
- CLAUDE.md and `.claude/agent-working-rules.md`.

## What the owner approved (pre-start summary, 2026-12-02)
1. **Agent steps use their capabilities.** An agent step whose version declares a capability can use it in a run: Browser on a connection, Sql on a connection, or Calculate.
2. **What the model sees:**
   - only the allowed actions, named and described from `ref.CapabilityOperations`;
   - never a connection, host, login, vault name or SQL text;
   - for Sql approved queries, the name and description only.
3. **Link gate.** Before every action, the Runner applies the same project link gate tools use.
   - If the project has no approved link, or the link does not allow the operation, the step fails with a plain error.
   - For example: "This project has no approved link to Vendor Portal."
4. **Secure text.** The builder-fixed Credential asset name is resolved at run time.
   - The Runner checks again that it is a Credential asset of this connection's login, in a scope this project can use (17a follow-up 3).
   - The value is typed from the vault through the existing secure text path.
   - It never appears in arguments, outputs, logs, telemetry or audit.
5. **SQL stays read-only,** through the existing validator and read-only login rules.
6. **Audit.** The existing `browser.*` and `relational.*` audit events gain a capability attribute. There is no new audit trail. Calculate actions are audited only if Calculate steps are audited today; don't invent a new event.
7. **Untrusted results.**
   - Page text, table cells and query results are untrusted text.
   - No result can add a capability, widen one, or change the connection.
   - Navigation stays inside the existing outbound rules.
8. **Existing tools are unchanged.** Old per-connection tools keep working and can be mixed with capabilities in one version.

## Data, not code (owner standing rule, 2026-12-02)
- **Data:**
  - action names and descriptions shown to the model;
  - the write or read class;
  - the enabled flag (from `ref.CapabilityOperations`);
  - argument shapes (from the connector operations catalog);
  - row, time and page caps (existing tenant settings and engine limits).
- **Code:**
  - one adapter per capability key (Browser, Sql, Calculate);
  - a check that every enabled operation row of a capability with an adapter maps to a runnable engine operation. A row without one is refused, never silently offered.
- Don't add a C# or TypeScript list of operations or descriptions.

## Scope
1. **Harness.**
   - Build the model's tool list from the agent version's capabilities: one action per allowed operation, and no connection or host parameter.
   - The existing tool-call limits per agent version apply to capability actions too.
   - Action names must not collide with tool names in the same version. Pick a stable naming scheme and test it.
2. **Runner.**
   - Map each capability action to the fixed connection declared on the version and route it to the engine adapter.
   - Run the project link gate, then the engine's own rules (outbound, revision binding, SQL validator).
   - Use the Broker lease and ProjectLinkPolicy exactly as tools do today.
   - The running project selects the link and its Credential asset (build-project-connections).
3. **Browser.**
   - The same session lifecycle as browser tools, auto-closed at the end of the step.
   - Secure text on `type_into` only, re-checked as in decision 4.
4. **Sql.** `describe_schema`, `read_table`, and `query` limited to the link's approved queries, by name.
5. **Calculate.** `evaluate` on the merged Expressions engine, with no connection and no link gate.
6. **Errors.** Plain step errors with stable codes for:
   - no link;
   - operation not allowed by the link;
   - operation disabled;
   - secure text asset not usable.
7. **No migration expected.** If one proves necessary, take the next free number when you finish (the last is `0084` after the 17a merge) and say why.
8. **No orchestration change.** This is inside the agent step activity. If you find you need one, stop and report before doing it.
9. **Docs.** Update the Agent Hub help page about capabilities in use (`frontend/console/src/features/help/content/`), `docs/platform-status.md` and `docs/implementation-log.md`.

## Out of scope
- Agent Hub and Studio screens, and the "Replace with a capability" helper (17d).
- Converting existing tools.
- Write SQL of any kind.
- More than one connection per capability.

## Tests
- **Harness:**
  - the version's capabilities become exactly the allowed actions;
  - no connection parameter;
  - descriptions come from the table;
  - a disabled operation is not offered;
  - names don't collide with tools;
  - tool-call limits count capability actions.
- **Runner, against real SQL on OwnerTest:**
  - a linked project runs Browser, Sql and Calculate actions;
  - an unlinked project fails with the plain error;
  - an operation outside the link's Selected list is refused;
  - a foreign tenant's connection is never reached.
- **Secure text:**
  - typed from the vault;
  - the value is absent from arguments, outputs, logs and audit;
  - an asset of the wrong type or scope is refused at run time.
- **Injection fixtures:** a hostile page, a hostile grid cell, a hostile query result and a hostile asset name. Each one cannot add or widen a capability or change the connection.
- **End to end:** one real run of an agent step with a Sql capability on the demo lab or a test fixture, plus one with a Browser capability on the local test site (17c fixtures).
- **Audit:** browser and relational events carry the capability attribute.
- **Fixed test data only** (Test Main, `tst-` names, Acme as the foreign tenant). Never insert tenants or users.

## Rules
- Follow CLAUDE.md:
  - OwnerTest only;
  - header and doc comments with "Steps:";
  - NLog only;
  - no AI mention and no Co-Authored-By in commits;
  - never push, never merge;
  - no hand-written DML or DDL.
- If a tool call is refused, stop and report it; never work around it.
- Isolation: worktree `C:\wt\cap2`, branch `feat/capabilities-17b`, ports 72xx (test Broker on 8844 for side runs; the full AgentRunner suite uses 8843, one run at a time).
- **Memory is tight:** one build or test process at a time; `MSBUILDDISABLENODEREUSE=1`, `-nodeReuse:false`, and `dotnet build-server shutdown` when finished.
- **Suites at merge:** the full AgentRunner suite (Runner and Harness are touched), the Agent Harness and AgentCatalog suites, and the Console suite if help content changes.
- **Reviews:** Security (link gate, secure text, injection, audit) and QA (end to end, gate refusals). Both are mandatory.
- At most 2 revision cycles.
- Expected size: about 2 builder-days.
