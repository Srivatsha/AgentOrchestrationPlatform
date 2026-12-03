# ADR 0007: Guarded agentic orchestration ("Bring any agent. Swyft governs every action it takes.")

<!-- File: 0007-guarded-agentic-orchestration.md. Architecture decision record for positioning Swyft as agentic process automation with guarded autonomy: agent kinds (Reasoning, Deterministic, External), bring-your-own coded agents over a standard contract, agents as tools, the Router step, autonomy zones with platform-enforced rules, the live delegation view, and the threat outline. Supersedes the reservation of number 0004 for "deterministic agents". Builds on ADR 0001 (connectors), ADR 0002 (agent contracts) and ADR 0006 (stages). -->

- **Status:** **Accepted** (owner, 2026-11-28). Each chunk built from it is walked through with the owner before it starts.
- **Decision owner:** product owner
- **Date:** 2026-11-28
- **Related:** ADR 0001 (connector framework, approved connections), ADR 0002 (typed contracts, `submit_result`, the output envelope), ADR 0003 (secrets), ADR 0005 (execution machines), spec section 21 (agents), `docs/audit.md`, queue steps 12.5, 13 to 18 and 22.
- **Supersedes:** the reservation of number **0004** for "deterministic agents". That idea is folded into this record as an agent kind (section 3). There will be no ADR 0004 on that topic.

## 1. Context

**What the owner said (2026-11-28):** the product feels like a legacy workflow model with LLM steps. We want a clear, different position, and a visible wow factor now.

**Where we are (master `bc1cc11e`):**
- An agent is a reusable, versioned object. A workflow pins one published version through the `agent.invoke` node.
- An agent version has instructions, a model alias, pinned tool versions, limits, and (ADR 0002) typed input and output schemas. It answers through the reserved `submit_result` tool in one envelope.
- Tool calls are checked against the version's pinned allow-list in the Harness and again in `PinnedToolBinding`. Caps today: 8 calls per model response, 32 per node (a tenant maximum also applies).
- Real credentials never reach a prompt. The Credential Broker leases them per call, after the project link policy (project connections, approved links).
- Every security-sensitive action writes an audit record through `IAuditWriter`, granted and denied alike. The audit log is append-only and hash-chained.
- The Runner interprets the workflow as a Durable Task Framework orchestration. Orchestration code is deterministic; all I/O happens in activities.
- Approvals are a workflow node. Agents never approve anything themselves.

**The gap:** the author draws every step. An agent can only think inside one step. There is no way to bring an agent that another team already built, and no way to let an agent choose what to do next while staying safe.

## 2. Decision

### 2.1 Position

> **Bring any agent. Swyft governs every action it takes.**

Swyft is **agentic process automation with guarded autonomy**. It is not an autonomous-agent product. The author decides where autonomy is allowed and how much. The platform enforces the limits. People stay in the loop where the author says so.

**Three levels, each one a step up, all in the same Studio:**

| Level | What it is | Who decides the next step | Status |
|---|---|---|---|
| 1. Workflow with agent steps | The author draws every step; agents work inside steps | The author | Today |
| 2. Agent-led orchestration inside guardrails | A supervisor agent picks which allowed agents and tools to use, and in what order, inside a marked area (an autonomy zone) | The supervisor, within rules the platform enforces | This ADR |
| 3. Coded agents | A developer or another team brings its own agent; Swyft calls it and governs it | The external agent decides how it works; Swyft decides what it may reach | This ADR |

**Out of scope, on purpose:** an AI that plans the whole process. The workflow stays in control (owner answer 2). Autonomy is a bounded area inside a workflow, never the workflow itself.

**Who builds with it (owner answer 3):** developers and other teams. Business users keep using templates and Agent Hub as today.

**The unique offering (owner answer 4):** Workflow Studio stitches agents of every kind together and orchestrates them inside guardrails. Other tools run agents. Swyft governs them: same versioning, approval, audit, cost caps and credential rules for every agent, whoever wrote it.

### 2.2 Overview

```mermaid
flowchart LR
  subgraph Studio[Workflow Studio]
    WF[Workflow graph]
    Z[Autonomy zone frame]
  end
  subgraph Runner[Agent Runner - DTF orchestration]
    ORCH[Orchestration: deterministic]
    ACT[Activities: agent turn, router, ask-a-person]
  end
  subgraph Gov[Governance layer]
    POL[Zone and caps policy]
    AUD[IAuditWriter]
    BRK[Credential Broker]
    GW[LLM Gateway]
  end
  subgraph Agents[Agent kinds]
    R[Reasoning - Agent Hub]
    D[Deterministic - rules]
    E[External - hosted by its team]
  end
  WF --> ORCH
  Z --> ORCH
  ORCH --> ACT
  ACT --> POL
  POL --> AUD
  ACT --> R
  ACT --> D
  ACT -->|A2A or HTTPS JSON via approved connection| E
  R --> GW
  R -->|pinned tools| BRK
  E -.->|run-scoped token| GW
```

## 3. Agent kinds

One **Agent** object, with an explicit **Kind**:

| Kind | What it is | Model use | Status |
|---|---|---|---|
| **Reasoning** | Configured in Agent Hub: instructions, model alias, pinned tools | Uses a model through the LLM Gateway | Today |
| **Deterministic** | Rules and code paths with no model (a validator, a matcher, a calculator) | **None, guaranteed** | Later (section 11) |
| **External** | A coded agent hosted by its own team, reached over a standard contract | Its own business; Swyft sees only inputs and outputs | This ADR |

**Rules for all kinds (nothing is weaker for an outside agent):**
- **Same versioning.** Immutable published versions, one draft per agent, pin by version. Never "latest".
- **Same second-person publish.** The maker-checker rule of the catalog applies. An External version also pins its approved connection (3.1 below), so publishing it means a second person has seen where it points.
- **Same typed contract.** Input and output schemas (ADR 0002) are **mandatory** for Deterministic and External agents. Reasoning agents keep the optional rule for existing versions; new Reasoning versions used inside a zone also need schemas.
- **Kind is always visible:** a badge in Agent Hub, on the Studio node and palette, in the run timeline, in audit records (attribute `agentKind`) and in the usage page.
- **Deterministic guarantee:** enforced at publish. A Deterministic version with a model alias, or with a pinned tool that calls a model, is refused. At run time its call path has no route to the LLM Gateway.
- **The tool-calling path is the one calling path.** A Deterministic or External agent is called like a tool (section 5), so caps, allow-lists and audit apply to it with no new gate.

## 4. External agents ("bring your own agent")

### 4.1 Principle

The team **hosts** the agent. Swyft **calls** it. Swyft never runs uploaded code in this decision (section 4.8).

### 4.2 Contract

- **Preferred: A2A** (Agent2Agent protocol). The agent publishes an **Agent Card** (name, skills, endpoint, auth schemes). Swyft sends a **task**, reads **status**, and receives **artifacts**.
- **Minimum: plain HTTPS JSON.** `POST {endpoint}/invoke` with `{ idempotencyKey, input, runContext }`, answer `{ status, result, summary, artifacts, issues, confidence }`. This is the ADR 0002 envelope, so the rest of Swyft sees no difference. Long work returns `202` plus a status URL; Swyft polls.
- The mapping from A2A and from plain JSON to the ADR 0002 envelope lives in **one adapter** inside the new `ExternalAgents` seam. The Studio, orchestration and audit code know only the envelope.
- **No third-party A2A library in the core.** The wire format is small JSON over HTTPS; we hand-build the adapter (owner rule: minimise third-party libraries).
- **Agent Card is a hint, not a trust anchor.** The author types the endpoint when registering. The Card fills in suggestions (skills, schema drafts) that a person reviews. A changed Card never changes a published version (it is pinned data; T7 in section 9).

### 4.3 Reached only through an approved connection

- An External agent version pins a **connection** of a new connector type, `ExternalAgent`, in the existing connector framework (ADR 0001).
- The connection has the usual second-person approval, a destination (host) bound to its credential, and project links (an admin links it to a project, a second person approves).
- Credentials for the agent's endpoint are leased by the **Credential Broker** per call, after the link policy, exactly as for other connectors. They are never part of any prompt and never held by a Reasoning agent.
- The Runner's `IProjectConnectionLinkGate` runs first. A project that has no approved link cannot call the agent.
- The read-only rule for data connections is kept. An External agent does not get new rights over data; it gets only what the link and its pinned tools allow.

### 4.4 Calling rules

```mermaid
sequenceDiagram
  participant O as Orchestration (deterministic)
  participant A as Activity: ExternalAgentCall
  participant P as Policy and audit
  participant B as Credential Broker
  participant X as External agent (team-hosted)
  O->>A: call agent version V, bound input
  A->>P: check link, caps, zone rules (audit granted or denied)
  A->>A: validate input against input schema
  A->>B: lease credential for the approved connection
  B-->>A: short lease
  A->>X: task with idempotency key, timeout
  X-->>A: result (or status URL, then result)
  A->>B: revoke lease
  A->>A: validate output against output schema, mark untrusted
  A->>P: audit result summary, usage, duration
  A-->>O: envelope (recorded in history)
```

- **Output is validated** against the version's output schema before any other step may use it. A mismatch gets no repair attempt (we cannot re-prompt a coded agent); the step fails `Validation`.
- **Output is untrusted data.** It is never put into a model's instructions. When a supervisor or another agent reads it, it goes in as quoted data in a clearly marked part of the prompt, and its text can never grant tools or change zone rules.
- **Timeouts and retries** follow the node's policy. A timeout is `Transient` and retried as the policy says; a schema failure is `Validation` and not retried.
- **Idempotency key per call:** derived from run, node and attempt number, sent to the agent. A retry reuses the key so a well-built agent does not act twice.
- Size caps on request and response, no redirects to other hosts, TLS required outside Development.

### 4.5 Optional callbacks (when the agent needs Swyft's models or tools)

- By default an External agent gets **nothing** from Swyft except its input.
- If the version declares `needsCallbacks`, Swyft sends a **short-lived, run-scoped token** (RS256 or ES256, like the service tokens; the Runner holds the private key). It lasts minutes and is bound to one run, one node and one agent version.
- The token allows only: the **LLM Gateway** (with the version's model alias, counted against the run budget), and the **tools pinned to that agent version**, through the same caps, allow-list and audit as any tool call.
- It **never** carries connection credentials. Credentialed tools run through the Broker as usual, with the same link policy.
- Every use of the token is audited, granted and denied. The token cannot be exchanged for another, and it dies with the step.

### 4.6 Starter templates

- **Python and C# starter templates** in the repository: a thin HTTP server (a few hundred lines, no heavy framework) that validates input, calls the team's code, and returns the envelope. They also serve a minimal Agent Card.
- **Adapters** for LangGraph and Semantic Kernel are shown as **examples** that sit behind the HTTP seam. They are samples, not dependencies of Swyft. We do not embed either framework.

### 4.7 What a team must build, and what Swyft gives

| Team builds | Swyft provides |
|---|---|
| The agent and its hosting | Contract, templates, test button ("Test this agent" with a sample input) |
| Input and output schemas | Validation, versioning, second-person publish |
| Its own secrets and logic | Approved connection, Broker lease, link policy |
| | Audit, usage, cost caps, run timeline, run-scoped callbacks |

### 4.8 Deferred: running uploaded code in Swyft's sandbox

Running a team's code inside Swyft needs isolation and network boundaries first (queue step 22). It is **explicitly deferred** until after step 22. This ADR does not design it.

## 5. Agents as tools

A lead (supervisor) agent may call **published agents of any kind** through the **existing tool-calling path**.

- **Same caps.** Agent calls count toward the per-response and per-node caps and the tenant maximum.
- **Allow-list per agent version.** The lead's version pins the agents it may call, as it pins tools today. A call to an agent that is not pinned is refused and recorded. Pinning is by version, never "latest".
- **Same audit.** Each call writes the same records, with the caller agent, callee agent, kind and depth.
- **Delegation depth limit:** default 3, set by the tenant, hard maximum 5.
- **Budget inherited, not reset.** A callee spends from the caller's remaining token and cost budget (and from the zone budget, section 7). A callee cannot be given more than is left.
- **Cycle prevention.** The delegation chain (agent id plus version) is carried in the call. A call that would repeat an entry already in the chain is refused with `DELEGATION_CYCLE`.
- The callee's typed contract is the tool's schema, so the lead sees exact inputs and outputs. The lead's tool schema list is built from the callee's published contract; it can never be edited by the caller.

## 6. Router step

A new node type, **`agent.router`** ("Router"):
- The author draws **outgoing branches** and names each one, with a short description.
- A model chooses **exactly one** branch and records a **reason** (a short string).
- It **refuses invented branches.** The output schema is an enum of the drawn branch names; anything else fails validation, with the one repair attempt of ADR 0002.
- **Fallback:** the author must set a deterministic fallback branch. If the model fails, times out, returns an invalid answer after repair, or the budget is exhausted, the workflow takes the fallback and the reason is recorded as `fallback`.
- **Replay-safe:** the decision is made inside an **activity**, and its result (branch, reason, usage) is recorded in history. On replay the orchestration reads the recorded result and never calls the model again.
- It is the first taste of autonomy: small, bounded and easy to explain. It is also the building block for the supervisor in zones.
- It reuses the Classifier / Router starter template's contract (ADR 0002, row 4), so existing agents can serve as routers.

## 7. Autonomy zones

### 7.1 What a zone is

A **zone** is a **frame on the Studio canvas** around a set of steps. It shares the frame component built for loops (queue step 12.5). Inside the zone a **supervisor agent** decides which of the allowed agents and tools to call, and in what order. Outside it, the workflow behaves exactly as today.

### 7.2 Zone rules are platform-enforced, not prompt text

The prompt may describe the goal. **The rules are enforced in code**, in the policy that sits in front of every agent turn and tool call:

| Rule | Meaning |
|---|---|
| **Allowed agents and tools** | A list of pinned agent versions and tool versions. Anything else is refused. |
| **Max steps** | Total agent turns and calls in the zone. |
| **Max tokens and cost** | A budget for the zone; callees spend from it (section 5). |
| **Max duration** | Wall-clock limit for the zone. |
| **Required checkpoints** | Conditions that need a person, for example "a person approves before the output field `readyToPay` may leave the zone". The zone's output is held until the checkpoint is satisfied. |
| **Data scope** | Only the project's **approved connections** (and the link's selected operations). The zone cannot widen them. |
| **Read-only rule kept** | The zone adds no write path. Write tools stay behind their own maker-checker and approvals. |
| **Output contract** | The zone has an output schema; the supervisor must finish with `submit_result` in that shape. |

Zone settings are part of the **workflow version** (immutable once published) and are checked at the **promotion gate**: pinned agents must be published, connections linked, budgets set, a checkpoint defined for every output field marked sensitive.

### 7.3 Ask a person

An **"ask a person" tool** is always available inside a zone. The supervisor calls it with a question and context. The zone **pauses on an approval task** (the existing approvals component, with its SLA, assignee and audit), and **resumes with the answer** as tool output. A rejection follows the owner's default (§23): the run ends `Cancelled`, unless the author mapped the zone's rejection path.

### 7.4 Blocked actions

When the supervisor asks for something outside the rules, the platform:
1. **Refuses** the call and tells the supervisor the plain reason (so it can try something else).
2. **Audits** it as denied with the zone, rule, agent and caller (granted calls are audited too).
3. **Shows it live** in the delegation view (section 8) with the rule that stopped it.

Repeated refusals have a limit (default 5 per zone run). After that the zone ends in the author's **zone failure branch**, so a confused supervisor cannot loop.

### 7.5 Enforcement sequence

```mermaid
sequenceDiagram
  participant O as Orchestration
  participant S as Activity: supervisor turn
  participant Z as Zone policy
  participant AU as IAuditWriter
  participant T as Agent or tool (any kind)
  participant H as Approvals
  O->>S: turn N (zone state, remaining budget)
  S->>S: model proposes next action
  S->>Z: may I call X with input I?
  alt allowed and within budget
    Z->>AU: granted
    Z-->>S: ok
    S->>T: call (caps, link policy, Broker as usual)
    T-->>S: result
  else outside the rules
    Z->>AU: denied (rule, agent, zone)
    Z-->>S: refused with plain reason
  else needs a person
    S->>H: ask a person (pauses the zone)
    H-->>S: answer
  end
  S-->>O: turn result recorded in history
  O->>O: next turn, or finish when submit_result passes the output schema and checkpoints
```

### 7.6 Determinism and replay

- **Each agent turn is an activity.** The orchestration only loops: "call the next turn activity with the recorded state, until the zone finishes or fails". It makes no model call, no clock read and no random choice itself.
- The supervisor's choice (action, reason, usage) is **recorded in history**. On replay, the orchestration reads the recorded results and does not call the model again.
- Zone state (turn count, spent budget, delegation chain, pending checkpoints) lives in the orchestration's own recorded data, not in memory.
- **Versioning:** the zone loop is a new orchestration code path. It ships behind a DTF **orchestration version**, so runs already in flight replay on the old code. Replay tests (crash and resume mid-zone, mid-approval, mid-external-call) are part of the chunk's definition of done. The full AgentRunner suite is mandatory before merge (CLAUDE.md).

## 8. Live delegation view

The run page gets a **delegation view**: the agent tree as it happens.

- A tree of nodes: supervisor, each agent or tool it called, nested calls. Each node shows kind badge, agent name and version, state (running, waiting for a person, succeeded, failed, **blocked**), duration and cost.
- **Blocked actions** appear in the tree with the rule that stopped them (for example "Not on this zone's allowed list").
- Budget bars for steps, tokens, cost and time against the zone limits.
- An "waiting for you" marker with a link to the approval when the zone asked a person.
- Updates reach the page through the existing run polling or event path; no new transport is introduced by this ADR.
- Redaction as everywhere: inputs and outputs are shown shortened and redacted, never secrets.

**Data model sketch (no migration numbers yet):**
- `execution.RunAgentCalls` (new): one row per agent turn or call: run, node, zone, parent call, agent id and version, `AgentKind`, depth, state, `BlockedRule`, tokens, cost, start and end. Tenant and project columns as other run tables. Append mostly; state updated through activities, with the terminal-status guard pattern the run status already uses.
- `agents.AgentVersions` gains `Kind` (Reasoning, Deterministic, External), and for External the pinned connection id, protocol (`A2A` or `Json`), `needsCallbacks`, and the callback limits. The published-immutable trigger also freezes them. Kind is checked at publish (3).
- `agents.AgentVersionDelegates` (new): the agents a lead version may call (pinned versions), like the tool pins.
- Workflow version JSON (registry): zone definitions inside the graph (rules, budgets, checkpoints). No new table; the existing version snapshot holds them.
- `connectors.ConnectorRegistry` gets the `ExternalAgent` type, and `connectors.ConnectorOperations` gets its `invoke` operation as data (ADR 0001 rule: operations are data).
- Audit: new event names only; the audit table is unchanged.

## 9. Security and threat outline

Controls are in the platform, not in prompts. A fuller threat note will go to `docs/architecture/threat-models/guarded-agentic-orchestration.md` with the first chunk, reviewed by the Security Engineer.

| # | STRIDE | Threat | Control |
|---|---|---|---|
| T1 | Tampering | **Prompt injection through external outputs** (an agent's text tries to give orders to the supervisor) | Output validated against schema; treated as untrusted data in a marked part of the prompt; tool and zone rules are enforced in code, so text cannot widen them; checkpoints for sensitive fields. |
| T2 | Information disclosure | **Data exfiltration via callbacks** (external agent asks Swyft's tools for data and sends it away) | Callback token allows only the Gateway and that version's pinned tools; link data scope applies; read-only rule; every callback audited; size caps; external endpoints only the approved connection's host. |
| T3 | Spoofing, elevation | **Token theft or reuse** | Run, node and agent-version scoped; lifetime in minutes; asymmetric signing, Runner-only private key; not exchangeable; audited; dies with the step. |
| T4 | Elevation | **Confused deputy** (a supervisor uses an agent's rights for a caller who should not have them) | Rights come from the pinned version and the project link, never from the caller's request; a callee gets no more than its own pins; the zone data scope is the intersection. |
| T5 | Denial of service | **Runaway cost or loops** | Zone and per-call budgets inherited not reset; max steps, duration, refusals; depth limit; tenant maximums; run budget stays in force. |
| T6 | Denial of service, tampering | **Delegation cycles** | Chain carried in the call; `DELEGATION_CYCLE` refusal; depth limit. |
| T7 | Spoofing | **Untrusted or changing Agent Cards** | Card is advisory; endpoint set by a person and second-person approved on the connection; a Card change never alters a published version; schemas come from the version. |
| T8 | Tampering, info disclosure | **SSRF via agent endpoints** | Endpoint bound to the approved connection destination; scheme and host checked; no redirects; private and link-local ranges refused unless the approved connection names them in a lab; no endpoint taken from agent output or a Card. |
| T9 | Repudiation | **Denied or missing actions** | Granted and denied both audited through `IAuditWriter`: caller, agent kind and version, zone, rule, trace id, outcome. Hash-chained. Never secrets, tokens or prompts. |
| T10 | Information disclosure | **Secrets in prompts or telemetry** | Credentials only through the Broker; secrets never in prompts. Span attributes and metric labels carry no prompts, run ids or secrets; names come from `TelemetryAttributeNames` and `TelemetryNames`. |
| T11 | Elevation | **A write path through a zone** | Read-only rule kept; write tools keep their own publish maker-checker and approvals; a checkpoint is required before sensitive outputs leave. |
| T12 | Spoofing | **A "deterministic" agent that quietly calls a model** | Publish refuses a model alias or a model-calling pin; no Gateway route on the call path; test proves it. |

**Telemetry:** operational spans and metrics use `ILlmSpanEmitter` and System.Diagnostics only (the OpenTelemetry package stays in the Observability project and the hosts). New attributes: `agentKind`, `zoneId` (hashed), `delegationDepth`. No prompts, run ids, keys or secrets.

## 10. Consequences

**Good:**
- A clear, different position that matches what customers worry about: control.
- Other teams can plug in with the tools they already use.
- One governance story for every agent kind.
- Builds on what exists: tool calling, contracts, connections, Broker, approvals, audit, DTF.

**Costs and risks:**
- A new orchestration path (zone loop) with replay risk. Mitigation: orchestration versioning, replay tests, full AgentRunner suite.
- A new outbound call type (External) and a new token type (callbacks): both need security review before merge.
- Supervisor quality varies with the model. Mitigation: refusals, budgets, checkpoints, failure branch; evaluations later (section 11).
- Two protocols to support (A2A and plain JSON). Mitigation: one adapter.
- More surface in Studio and the run page. Mitigation: small chunks, owner tests each one.

### 10.1 Alternatives considered

| Alternative | Why not |
|---|---|
| **Autonomous planner** (an AI plans the whole process) | Contradicts owner answer 2; hard to audit, approve or replay; unpredictable cost. Zones give the useful part with limits. |
| **In-process plugins** (load other teams' code into the Runner) | The Runner holds the service-token private key and reaches the Broker; foreign code inside it breaks the isolation we depend on. |
| **Embed a third-party agent framework** | Heavy, hard to replace, version churn, enterprise network friction (owner rule on libraries). Offer adapters behind the HTTP seam instead. |
| **Sandboxed uploaded code now** | Needs network boundaries (step 22) and a hardened runtime first. Deferred, not rejected. |
| **Only the plain JSON contract** | Simple, but A2A is becoming the common interop; we map it in one adapter and keep JSON as the floor. |

### 10.2 Effect on the queue (steps 13 to 18)

- **Steps 13 to 17** (queue dispatch, send email, failure status, test users, capabilities) are unchanged. They are plain workflow steps that zones and agents use.
- **Step 18, the AP demo,** is rebuilt as a **zone**: a **triage supervisor** (Reasoning) inside the zone, an **External agent** (a coded matcher hosted by a "team", the demo lab's second service), and a **rules check** (Deterministic, or a Map Data step until that kind exists). A checkpoint holds `readyToPay` until a person approves. The run page shows the live delegation tree, including one blocked action, which is the wow moment.
- **Step 19 (capability catalog assistant)** later lists agents of every kind in the palette.
- **Step 22 (network boundaries)** gates the sandbox decision.

### 10.3 Proposed chunk sequence

Small chunks, one at a time, the owner tests each one before the next starts.

1. **Canvas frames** (`build-studio-loop-frame`, step 12.5, already starting). Gives the shared frame component.
2. **Router step plus agents as tools** (`build-router-and-agent-tools`): `agent.router`, `Kind` column with Reasoning only, delegate pins, depth, cycle and budget rules, audit fields. Migration needed.
3. **Bring your own agent** (`build-external-agents`): `ExternalAgent` connector type, adapter (JSON and A2A), Broker lease, output validation, starter templates, "Test this agent", and the sample "finance contract agent" the demo uses. No callbacks token in version one (owner, 11.1). Security review mandatory. Migration needed.
4. **Autonomy zones, ask a person and live delegation view** (`build-autonomy-zones`): zone frame, policy, supervisor loop activity, ask-a-person, `RunAgentCalls`, run-page tree, orchestration version and replay tests. May split in two (zone engine, then the view) if it grows.

**After the AP demo (owner, 2026-11-28):**
5. **Workflow ingestion from blueprints** (`build-process-blueprints`, section 13). May take two or three chunks: blueprint format and compiler, guidelines as data, then sources (process documents through the assistant; BPMN and other tools later).

**Later:**
- **Evaluations gating publish:** each agent version carries a test set; publish is blocked when accuracy drops against the previous version.
- **Knowledge store:** owner discussion pending (tier 12); not scheduled here.
- **Deterministic agents authoring:** the `Deterministic` kind and its editor.
- **Sandboxed code:** after step 22.

## 11. Open questions for the owner

1. **Wow moment scope.** Is the first demo the AP zone with one blocked action, or must a customer's own coded agent run in the demo (needs chunk 3 first)?
2. **A2A or JSON first.** Build the plain JSON contract first and A2A in the same chunk, or ship JSON only and add A2A later?
3. **Callbacks in version one.** Ship the run-scoped callback token with the first External agent chunk, or leave callbacks out until a team asks for them (smaller, safer first release)?
4. **Who may register an External agent.** Tenant Admins and Project Owners only (proposed), or Authors too, with the connection approval as the gate?
5. **Zone refusal limit and depth.** Are the defaults (depth 3, hard maximum 5; 5 refusals per zone run; owner chose depth 3 hard maximum and 3 refusals, see 11.1) acceptable, or do you want stricter?
6. **Reasoning agents without schemas inside zones.** Require schemas for every agent used in a zone (proposed), even for old versions, or allow the old `{ text }` agents with a warning?

### 11.1 Owner answers (2026-11-28)

1. **The demo runs a real coded agent:** a sample "finance contract agent" built from the Python starter template, so chunk 3 (bring your own agent) comes before the AP demo.
2. **A2A and the plain JSON contract are both in chunk 3.**
3. **No callbacks in version one.** The run-scoped callback token waits until a team asks for it.
4. **Only Tenant Admins and Project Owners may register an External agent.**
5. **Stricter limits: delegation depth 3 as the hard maximum (no raise to 5), and 3 refusals per zone run.** These replace the defaults in sections 5 and 7.4.
6. **Schemas are required for every agent used in a zone.** Old `{ text }` agents cannot be placed in a zone.

## 12. Why a team brings its agent to Swyft

Building an agent is not the hard part in a large company; getting it into production is. Teams stall on security review, credentials to real systems, approvals, audit, retries and operations. The pitch to an agent builder: **"Write the brain. Swyft gets it into production, across the company, without another security review."**

| What the team gets | Why it matters to them |
|---|---|
| Governance already in place | Second-person publish, audit and the read-only rule exist, so the agent rides the platform's security approval instead of starting its own |
| No secrets to manage | The platform supplies data through approved connections; the team never asks for production credentials |
| Reach | Once published, every project and workflow in the company can find and pin it in Agent Hub |
| Production plumbing | Durable runs, retries, queues, scaling, people in the loop, approvals |
| Proof of value | Usage, cost and outcomes per version, and how often people override it |
| Safe releases | Workflows pin a version, so a new release never breaks its users |
| No rewrite, no lock-in | The agent stays in its own stack and joins over A2A or the JSON contract |

The AP demo shows this with the finance team's sample agent: a small Python service with no credentials, governed on every call.

## 13. Workflow ingestion from blueprints (after the AP demo)

Hand-drawing every workflow should become the exception. Workflows are created from a **Swyft Process Blueprint**, one declarative format (goal, stages, systems, agents, autonomy zones, checkpoints, rules) that sits between every source and the workflow graph.

1. **Sources to blueprint.** A blueprint file written directly or kept in source control; a process document (an SOP as PDF or Word) or a plain description, which the Studio assistant drafts into a blueprint; later BPMN exports and flows from other automation tools.
2. **Blueprint to workflow.** A deterministic compiler (no model) turns the blueprint into the graph, zones and agent pins.
3. **Guidelines as data.** Tenant guidelines (for example: every write needs an approval, every zone has a budget, External agents are pinned) check the blueprint before anything is created. This takes up the parked "platform rules as data" idea.
4. **Review.** Studio shows the generated workflow as a diff for review; promotion still needs a second person.

The model only drafts. The compiler and the guidelines decide what is allowed, and a person approves. A generated workflow never bypasses the promotion gate.

## 14. Amendment A2: one agent-call contract, read-only delegation (owner, 2026-12-03)

Context: before step 17.1b, the owner asked whether agents should be called "as tools" at all, and whether A2A could run local agents too. Explainer: https://claude.ai/artifact/TYBXggid3K1G2PxSqrLNaK.

1. **The model always sees tools.** Every model API offers only tool calls, so a lead agent sees one tool per pinned agent. "Agent as tool" is the model-facing shape, not the transport.
2. **One agent-call contract, A2A-shaped and owned by Swyft.** Every agent call, local or outside, uses the same contract: an Agent Card (name, version, kind, skills, input and output schemas), task states (submitted, working, input-required, completed, failed, canceled, plus Swyft's `refused`) and result parts (data, optional text). The gate in section 5 (pins, depth 3, `DELEGATION_CYCLE`, shared limits, audit) applies before any transport.
3. **A transport adapter per kind of callee.** **Local** runs a Swyft agent in-process, with no network hop (17.1b). **A2A** reaches an outside agent over HTTP through an approved connection (17.2; section 4 unchanged). Local agents do not use A2A over the wire: that would add a hop, a token and a tenant re-check per call, and tie the core to the wire spec. The contract types know nothing about HTTP or any A2A library; a spec change touches only its adapter.
4. **MCP is the tool-side counterpart.** MCP connects agents to tools and data; A2A connects agents to agents. An MCP client adapter (the "MCP server" connection type) plugs in on the tool side of the same gate. Exposing Swyft agents to outside callers (inbound A2A or as an MCP server) is a later, separate decision with a security review.
5. **Read-only delegation until zones.** A called agent runs inside the calling step, so a retried step reruns the whole tree. Until each call is a durable task (17.3), a called agent may only read and decide: publish refuses a delegate pin when the callee, or any agent it can reach, has a write tool or capability or can ask a person (`DELEGATE_NOT_READ_ONLY`). Writes and approvals stay workflow steps.
6. **Ask a person inside a zone (17.3).** A sub-agent that needs a person moves its call to input-required; an approval task is created under the normal rules; the tree waits with its state recorded. If the person **rejects**, the rejection returns to the lead agent as the sub-agent's answer and the lead must take a fallback; the run is not cancelled. Workflow approval steps keep ending the run `Cancelled` (section 23 of the specification defaults).
