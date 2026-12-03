---
name: build-external-agents
description: Queue step 17.2 (ADR 0007 section 4 and amendment A2, owner 2026-11-28 and 2026-12-03) - bring your own agent. A team hosts its coded agent; Swyft calls it as Kind External through the one A2A-shaped agent-call contract, adding an A2A transport adapter (A2A v1.0, JSON-RPC over HTTPS) and a plain JSON option behind the same gate. Reached only through an approved ExternalAgent connection with a Credential Broker lease per call; output validated against the version's output schema and treated as untrusted; no callbacks in version one; Python and C# starter templates and a sample finance contract agent for the demo. Needs 17.1b-1 merged first.
---
<!-- File: SKILL.md. Build brief for queue step 17.2, written 2026-12-03 against master fa33381b while 17.1b-1 (build-agents-as-tools, branch feat/agents-as-tools) is in build. It depends on 17.1b-1's contract, Kind, delegates and RunAgentCalls, so it cannot start until that part is merged. Needs the owner's go-ahead on the pre-start summary before it starts. -->

# Build: Bring your own agent - External agents (17.2)

## Depends on
- **17.1b-1 merged** (`build-agents-as-tools` Part 1): the A2A-shaped agent-call contract (Agent Card shape, task states, result parts), `ref.AgentKinds` and `agents.AgentVersions.Kind`, `agents.AgentVersionDelegates`, the delegate gate (pins, depth 3, `DELEGATION_CYCLE`, shared allowance, read-only rule) and `execution.RunAgentCalls`. This chunk adds a transport adapter and a Kind; it does not redesign any of these.
- 17.1b-2 (screens) does not block the back end of this chunk, but the Agent Hub screens of this chunk reuse its "Agents this agent may call" section and run-page tree.

## Read first
- `docs/architecture/decisions/0007-guarded-agentic-orchestration.md`:
  - section 3 (Kind; schemas mandatory for External);
  - **section 4** (4.2 contract, 4.3 approved connection, 4.4 calling rules and sequence, 4.6 templates, 4.7, 4.8 deferred sandbox);
  - section 9 (threats T1 to T7);
  - 11.1 (owner answers);
  - **section 14, amendment A2** (one Swyft-owned A2A-shaped contract; Local and A2A adapters; read-only delegation until zones).
- `.claude/skills/build-agents-as-tools/SKILL.md`: the contract, the gate and `RunAgentCalls`, exactly as merged. Read the merged code, not only the brief.
- Connector framework (ADR 0001):
  - `connectors.ConnectorRegistry`, `connectors.ConnectorOperations` (operations are data; Status Available or Planned);
  - `src/AgentCatalog/.../Domain/Rules/ConnectorOperationRule.cs` (`HasRuntime`, `CONNECTOR_NOT_AVAILABLE`, `OPERATION_NOT_AVAILABLE`);
  - the connection wizard plug-in contract `IConnectionTypeRegistration` (`ConnectionTypes.cs`) and `GET /api/v1/connection-types`;
  - connection approval (second person), `connectors.ProjectConnectionLinks` and `ProjectConnectionLinkOperations`, and the Runner's `IProjectConnectionLinkGate`.
- Credential Broker lease path as the other connectors use it (`ICredentialBrokerClient` in AgentRuntime, the HttpApi tool runtime `DefinitionToolRuntime`), and `docs/secrets.md`.
- `docs/audit.md`, CLAUDE.md, `.claude/agent-working-rules.md`.

## What the owner wants
1. **A team brings its own coded agent.** The team hosts it. Swyft calls it, and never runs uploaded code (section 4.8 stays deferred).
2. **It looks like any other agent.**
   - An External agent is an Agent with Kind **External**: versioned, one draft, second-person publish, pinned by version.
   - Input and output schemas are **mandatory**.
   - It can be pinned in an agent step (`agent.invoke`) and, through 17.1b, in "Agents this agent may call".
3. **Reached only through an approved connection** of a new connector type `ExternalAgent`. The connection has the normal second-person approval, the destination is bound to its credential, and a project link is approved by a second person. A project without an approved link cannot call the agent.
4. **Two ways to talk, one contract.**
   - **A2A (preferred).** A2A v1.0: Agent Card, `message/send` and `tasks/get` over JSON-RPC 2.0 on HTTPS. Task states map to the Swyft contract states. Result artifacts and parts map to the contract's data and text parts.
   - **Plain JSON (minimum).** `POST {endpoint}/invoke` with `{ idempotencyKey, input, runContext }`; the answer is the ADR 0002 envelope. Long work returns `202` with a status URL that Swyft polls.
   - Both are adapters behind the same gate. Studio, orchestration and audit see only the contract and the envelope.
5. **Only Tenant Admins and Operators register External agents** (owner 2026-12-03, replacing "Project Owners" from 2026-11-28). "Register" covers both the `ExternalAgent` connection and the External agent; approval and publish still need a second person.
6. **No callbacks in version one** (queue note, 2026-11-28). An External agent gets nothing from Swyft but its input: no model access, no Swyft tools, no tokens. `needsCallbacks` exists as a column, is always false, and is refused if set.
7. **Starter templates** in Python and C#: a thin HTTP server (a few hundred lines, no heavy framework) that validates input, calls the team's code, returns the envelope or A2A answers, and serves a minimal Agent Card. Both protocols.
8. **A sample finance contract agent for the AP demo:** a coded matcher hosted as the demo lab's second service, made from the C# template.

## Owner decisions in force (do not reopen)
- **One contract (A2):** this chunk adds the **A2A adapter** and the **plain JSON adapter** under the 17.1b contract. It adds no new gate, no new dispatcher and no second agent-call path.
- **No third-party A2A library in the core.** The wire format is small JSON over HTTPS, hand-built inside the adapter (minimize-third-party rule). The adapter is the only code that knows A2A field names. MCP is out of scope.
- **The Agent Card is a hint, not a trust anchor.** The author types the endpoint. The Card only pre-fills suggestions (skills, schema drafts) that a person reviews. A changed Card never changes a published version.
- **Kind External becomes Available** in `ref.AgentKinds`, with an adapter check (`HasRuntime` pattern) at startup and in a test.
- **The `ExternalAgent` connector type and its `invoke` operation are data** in `connectors.ConnectorRegistry` and `connectors.ConnectorOperations`, marked Available only together with the runtime. `ConnectorOperationRule.HasRuntime` gains exactly `ExternalAgent invoke`.
- Depth 3, `DELEGATION_CYCLE` and the shared allowance apply to External calls unchanged. An External agent is always a **leaf**: it cannot call back into Swyft, so it never extends the chain.

## Design (agreed shape; the builders confirm against the merged 17.1b code)
- **Seam.** A new `ExternalAgents` component (`src/ExternalAgents/AgentPlatform.ExternalAgents.{Domain,Application,Infrastructure}`) holds the two transport adapters and the Agent Card reader. The Runner's delegate binding and the `agent.invoke` executor pick the adapter by Kind (Reasoning: Local; External: the protocol pinned on the version).
- **Version data** (migration):
  - `agents.AgentVersions` gains, for External: the pinned connection id, `Protocol` (from a seeded ref table: `A2A`, `Json`), and `NeedsCallbacks` (false, checked).
  - The published-immutable trigger freezes them.
  - Publish refuses an External version without both schemas, without an approved `ExternalAgent` connection in the same tenant, or with `NeedsCallbacks` true.
- **Calling sequence (ADR 4.4).** Each step below runs inside the activity:
  1. Link gate (`IProjectConnectionLinkGate`), then the 17.1b gate (pin, depth, cycle, allowance).
  2. Validate the input against the input schema.
  3. Lease the credential from the Broker for the approved connection.
  4. Call the agent with an idempotency key (from run, node, attempt and call id) and a timeout.
  5. For A2A, poll `tasks/get` or the plain JSON status URL until a terminal state or the timeout.
  6. Revoke the lease.
  7. Validate the output against the output schema, with **no repair** (a coded agent cannot be re-prompted). A mismatch is `Validation` and is not retried.
  8. Record `RunAgentCalls` and audit, return the envelope.
- **State mapping.** A2A `submitted`, `working`, `input-required`, `completed`, `failed`, `canceled`, `rejected` and `auth-required` map to the contract states.
  - `input-required` and `auth-required` are refused as `failed` with code `EXTERNAL_NEEDS_INPUT` until 17.3 brings durable tasks. The step does not wait.
  - Plain JSON `status` maps the same way.
- **Errors.** A timeout is `Transient` and retried as the node policy says; a schema failure is `Validation`; HTTP 4xx (not 429) is `ToolFailure`; 429 and 5xx are `Transient`. A redirect is refused.
- **Limits** as tenant settings (seeded defaults, not constants): request size, response size, call timeout, poll interval and poll ceiling. TLS is required outside Development, and loopback is allowed only in Development (the destination-simplification rule).
- **Registration.**
  - The connection wizard registers `ExternalAgent` (Details: endpoint and protocol; Test: an Agent Card fetch for A2A, or a sample `invoke` that the author reviews; no Discover).
  - The agent editor for Kind External lets an author pick the approved connection, fetch the Card to pre-fill skills and schema drafts, and edit and save the schemas.
  - "Test this agent" with a sample input.
- **Console (small, in this chunk):**
  - a Kind badge "External" in Agent Hub and on the run-page tree line;
  - the External option in the agent editor;
  - the connection wizard card.
  - Follow the minimal run-page rule from 17.1b-2: one short line, details on click. A mockup goes to the owner before any UI is built.

## Threat note (security review must check each)
- **SSRF through the agent endpoint.** The destination is fixed by the approved connection and bound to its credential. The Agent Card's `url` and any status URL must stay on the approved host; otherwise the call is refused (`EXTERNAL_DESTINATION_MISMATCH`). No redirects, and loopback only in Development.
- **Resource exhaustion.** Response size cap, call timeout and poll ceiling. The call counts toward the shared allowance and the node timeout.
- **Output injection into a lead's prompt.** Only the **validated data part** goes back to the caller. The text part is shortened and cleaned (the Router's rules: control, bidi and zero-width characters removed, cut at 1000 characters, never split a surrogate pair), and marked as quoted, untrusted data. It never enters instructions and can never grant tools.
- **Credential exposure.** A Broker lease per call, revoked after. The credential never appears in prompts, logs, audit, spans, `RunAgentCalls` or error messages. Never log the endpoint's query string.
- **Card tampering (T7).** The Card is pinned data at publish; a changed Card changes nothing. Checking the Agent Card signature (A2A v1.0 signed cards) is **optional** in this chunk: verify it when present and show the result, but don't require it (owner decision 3).
- **Replay and duplicates.** The idempotency key is reused on retry. DTF records the result, so replay never calls the agent.

## Part split (proposed, per the small-chunk rule)
- **17.2a back end:** migration, the `ExternalAgents` seam, both adapters, the connector type and operation as data, Kind Available, publish rules, gate integration, audit, telemetry and tests.
- **17.2b Console, templates and demo agent:** the wizard card, the External agent editor and Test, the badges, the Python and C# templates, the sample finance contract agent in the demo lab, and help pages.

## Tests (OwnerTest, fixed test data, Test Main with `tst-` names)
- **Unit:**
  - the state mapping, for every A2A state and every plain JSON status;
  - error categories;
  - `NeedsCallbacks` refused;
  - publish refuses missing schemas, an unapproved or foreign connection, or the wrong connector type;
  - the Card cannot change a published version;
  - `HasRuntime` covers `ExternalAgent invoke`;
  - every Available Kind and Protocol has an adapter;
  - text part cleaning.
- **Integration with a local fake agent** (an in-test HTTP server on a 76xx port, both protocols):
  - success, long-running poll, timeout, oversized response, schema mismatch (no repair), redirect refused, destination mismatch refused;
  - `input-required` refused as `EXTERNAL_NEEDS_INPUT`;
  - the lease is taken and revoked, and the credential appears in no log or audit record (scan them);
  - a project without an approved link is refused before any HTTP call;
  - `RunAgentCalls` rows and audit for granted and refused calls.
- **Real DTF:**
  - a counted replay test (the fake agent's call count doesn't change on replay);
  - a retry reuses the idempotency key;
  - an External agent as a delegate of a Reasoning lead (depth 1) through the 17.1b gate.
- **Templates:** each template's own small test, plus one end-to-end call from the Runner to the C# template in Development.
- **Suites at merge (one heavy run at a time):**
  - AgentCatalog (includes the connector framework tests);
  - CredentialBroker;
  - Audit;
  - the new ExternalAgents tests;
  - the **full AgentRunner suite** (the Runner changes);
  - and, for 17.2b, the Console suite plus `npm run build`.
- **Reviews:** **Security (mandatory**: the threat note, the link gate, Broker leases, the leak scan, the registration permission) and QA (state mapping, replay, retries and idempotency, limits). At most 2 revision cycles.

## Out of scope
- **Callbacks** (ADR 4.5: run-scoped token, LLM Gateway, pinned tools). Not in version one.
- **Waiting on `input-required`** or multi-turn with the outside agent (17.3 durable tasks).
- Running uploaded code in Swyft (4.8, after step 22).
- MCP (client or server).
- Publishing Swyft's own agents over A2A (inbound): a separate decision with its own security review.
- LangGraph and Semantic Kernel adapters (examples only, later).
- Streaming (`message/stream`) and push notifications. Polling only.

## Owner answers (2026-12-03)
1. **An External agent is not "can write" from Swyft's side.** Nothing is shared with it except the connection used to call it (no Swyft tools, credentials, tokens or callbacks), so it may be pinned as a delegate. Its own side effects are the hosting team's responsibility, stated on the connection and in the help.
2. **Two parts, to finish sooner:** 17.2a back end, then 17.2b Console, templates and demo agent, each tested before the next.
3. **Agent Card signature:** optional now (verify and show when present); a required-signature tenant setting comes later.
4. **Who registers:** **Tenant Admins and Operators** (the seeded `Operator` persona, migration 0080). Registering covers the `ExternalAgent` connection and the External agent; approval and publish still need a second person. Check via persona permissions, not role names in code.
5. **Mockups for all UI** before any screen is built (owner). Mockup for owner approval: https://claude.ai/artifact/RVQHxu75LdYVkysud32VYV (screens 7-12: connection type, test with Agent Card and signature, External agent editor, test and publish review, run-page line and failure chips, help page with templates).

## Kind labels (owner, 2026-12-03)
Kind codes stay internal (`Reasoning`, `Deterministic`, `External` in `ref.AgentKinds.KindCode`). Screens show only the label from data:
- Reasoning: chip **AI**, full name **In-house AI agent**
- Deterministic: chip **Deterministic**, full name **In-house deterministic agent** (hidden while not available)
- External: chip **External**, full name **External agent**

The screen never shows the word "Reasoning". `ref.AgentKinds` carries both labels (a short chip label and a full name). The seed change goes on the pending 17.1b branch before it merges.

## Rules
- Follow CLAUDE.md:
  - OwnerTest only; apply the migration with the migration tool and `--connection-string` to OwnerTest (next free number when you finish); never create or drop a database; never touch AgentPlatformDev;
  - header and doc comments with "Steps:"; NLog only;
  - audit through `IAuditWriter` (granted and denied; never secrets, tokens or key ids);
  - every secret through `IPlatformSecretProvider` and the Broker; no vault code outside the Secrets adapters;
  - no hard-coded growable lists (Kind, Protocol and limits are data);
  - project access through `IProjectAccessPolicy`;
  - telemetry names from `TelemetryAttributeNames`, never endpoints or run ids in labels;
  - no AI mention and no Co-Authored-By in commits; never push, never merge;
  - no hand-written DML or DDL outside migrations.
- If a tool call is refused, stop and report it. After a failure, diagnose and fix once; stop after two.
- **Isolation:**
  - worktree `C:\wt\extagent`, branch `feat/external-agents` (17.2b: `feat/external-agents-ui`) from master after 17.1b-1 is merged;
  - ports 76xx (fake agents and test hosts); test Console 5197;
  - never 5000, 5173-5180, 5190-5196, 8443, 8800, 8844 or 66xx; 8843 only for the full AgentRunner suite, one run at a time;
  - the demo lab is untouched until 17.2b, which adds the sample agent only with the owner's agreement on its port.
- **Memory is tight (16 GB):** one heavy build or test at a time; `MSBUILDDISABLENODEREUSE=1`, `-nodeReuse:false`, and `dotnet build-server shutdown` after each.
- **Docs:**
  - `docs/platform-status.md` and `docs/implementation-log.md` (marked NOT YET MERGED);
  - ADR 0007 status note for section 4;
  - the Agent Hub and Connections help pages (17.2b);
  - a short `docs/external-agents.md` for teams: the contract, both protocols, templates and the rules.
- Expected size: 17.2a about 2 builder-days; 17.2b about 1.5 builder-days.
