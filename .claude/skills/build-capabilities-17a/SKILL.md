---
name: build-capabilities-17a
description: Queue step 17a (owner go-ahead 2026-12-01; design brief agreed 2026-11-29) - agent versions declare capabilities ("may use Browser on Vendor Portal"), with a code registry, the agents.AgentVersionCapabilities table, save/publish validation, second-person publish for write operations, and a capability-types read route. No run-time exposure yet (17b) and no screens (17d).
---
<!-- File: SKILL.md. Build brief for step 17a, the declaration half of capabilities (decision B). The design is .claude/skills/build-capability-catalog-and-assistant/step17-brief.md; read it first. -->

# Build: capabilities 17a (registry, declarations, validation)

## Read first
- `.claude/skills/build-capability-catalog-and-assistant/step17-brief.md`: the agreed design (§1 terms, §2 declaring and limiting, §4 data, §5 security, owner answers 1–7).
- CLAUDE.md and `.claude/agent-working-rules.md`.

## Owner decisions in force (2026-11-29)
1. **One fixed connection per declaration.** A version can't have more than one connection per capability.
2. **Existing per-connection tools stay.** They're labelled the older style, with no automatic conversion. (The draft-only "Replace with a capability" helper belongs to 17d.)
3. **Write operations need second-person publish.** Browser click and type count as writes.
4. **Secure text is a builder-fixed field only,** never chosen by the model. Store it as the name of a Credential asset, never a value.
5. **SQL approved queries** are exposed by name and description only. (This is enforced in 17b; 17a just stores the operation keys.)
6. **The assistant context stays Console-only** (done in 17e).

## Scope
1. **Capability list as data (owner, 2026-12-02: "coming from database rather than hard coded").** Capability types and their operations (names, descriptions, Read or Write, enabled) live in `ref.CapabilityCodes` and `ref.CapabilityOperations`, read through a cached reader. Code keeps only the set of capabilities that have a run-time adapter (like `ConnectorOperationRule.HasRuntime`); a row with no adapter is listed as not available. The fields below describe the data.
   - Each capability has: key, engine, operation keys, side-effect class (Read or Write) per operation, and a short action description.
   - Part 1 capabilities:
     - `browser`: open, navigate, click, type, read, extract_table, plus optional secure text;
     - `sql`: describe, readTable, approvedQuery; read-only.
   - Also register `calculate`. It's connection-less and uses the merged Expressions engine (run-time exposure is 17b). The table and validation must allow a capability that needs no connection, and must refuse a connection on it.
   - A test proves that every operation key exists in `connectors.ConnectorOperations` and is Available.
2. **Data.**
   - New table `agents.AgentVersionCapabilities`: AgentVersionId, CapabilityKey, ConnectionId (null only for connection-less capabilities), AllowedOperations, SecureTextAssetName (optional), TenantId.
   - New table `ref.CapabilityCodes`.
   - A trigger keeps rows immutable once the version is Published, following the existing `agents.AgentVersionTools` pattern.
   - Unique per (AgentVersionId, CapabilityKey).
   - One migration at the next free number when you finish. The last is `0081`.
3. **Save and publish validation** (agent version draft save, publish, and the DB trigger where applicable):
   - the connection is in the same tenant and Active, with the right engine for the capability;
   - every allowed operation belongs to the capability and is Available;
   - one connection per capability;
   - a write operation, or secure text, marks the version as needing second-person publish. Reuse the existing maker-checker path; the author can't publish their own.
   - Refusals are plain-language errors with a stable code.
4. **API.**
   - The agent version create, update and read endpoints carry `capabilities: [{capabilityKey, connectionId, allowedOperations[], secureTextAssetName?}]`.
   - New read route `GET /api/v1/capability-types` lists the registry: keys, names, engines, operations with Read/Write, and descriptions.
   - Keep `/api/v1/capabilities` free for part 2.
   - Tenant comes from claims, with the existing agent permissions and project scoping (agents are Tenant or Project scoped, per build-agent-sharing).
   - Audit the declaration changes through `IAuditWriter`, as agent changes are audited today.

## Out of scope
- Harness and Runner exposure, the link gate at run time, adapters and end-to-end runs (17b).
- Agent Hub and Studio screens (17d).
- Any change to connectors.*, project links or the Broker.

## Tests
- **Registry:** operation keys exist and are Available.
- **Validation:** wrong tenant, inactive connection, wrong engine, unknown or unavailable operation, two connections for one capability, a connection on `calculate`.
- **Maker-checker:** a write operation needs a second person, the author is refused, and a read-only version is unchanged.
- **Immutability:** rows can't change after publish (trigger).
- **API:** round trip, capability-types listing, foreign tenant and foreign project refused with the same 404.
- **Fixed test data only** (Test Main, `tst-` names, Acme as the foreign tenant). Never insert tenants or users.

## Rules
- Follow CLAUDE.md:
  - OwnerTest only;
  - header and doc comments with "Steps:";
  - NLog only;
  - no AI mention and no Co-Authored-By in commits;
  - never push, never merge;
  - read-only DB queries by hand (the migration tool applies the migration to OwnerTest).
- If a tool call is refused, stop and report it; never work around it.
- Isolation: worktree `C:\wt\cap`, branch `feat/capabilities-17a`, ports 72xx.
- `MSBUILDDISABLENODEREUSE=1`, and `dotnet build-server shutdown` when finished.
- **Memory is tight on this machine: run one build or test process at a time.**
- **Suites at merge:** the agent catalog tests (AgentPlatform.AgentCatalog.Tests and the agent route tests in AgentPlatform.WebApiGateway.Tests or AgentPlatform.PlatformApi.Tests), plus the full AgentRunner suite, because publish and maker-checker are touched.
- **Reviews:** Security (maker-checker and declaration validation) and QA.
