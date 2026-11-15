# ADR 0002: Agent contracts (typed input and output) and the starter agent set

<!-- File: 0002-agent-contracts-and-starter-agents.md. Architecture decision record for how agents declare typed input and
     output so workflows can stitch them together, and which minimum set of agents and tools the platform ships once the
     connector engines exist. Status: Proposed, awaiting owner review. Builds on ADR 0001 (connector framework). -->

- **Status:** **Accepted** (owner, 2026-11-15). Owner decisions are in section 6 and override anything earlier in this record.
- **Decision owner:** product owner
- **Related:** ADR 0001 (connector framework; engines, connections, the artifact store, the 1,000-record cap), spec §8 (Harness), §21 (agents and tools), `build-agent-invoke`, `build-browser-engine`, `build-prompt-library`

## 1. Context

**How agents work today (master `194fbca2`):**
- An agent version has system instructions, a model alias, pinned tools and limits.
- The `agent.invoke` node passes a free-text `TaskInput` (bindable) and gets back free text plus tool-call records.
- There is **no input or output schema**, so a workflow cannot reliably:
  - read a field from an agent's answer;
  - branch on it;
  - pass it to the next agent;
  - check at promotion time that two steps fit together.

**What the owner asked (2026-11-15):**
- Plan the agents and tools to create once the engines are ready: Playwright, mainframe and data-fetcher agents.
- Define the bare minimum set needed to stitch workflows together.
- Define how agents' inputs and outputs interact through a defined schema.

## 2. Decision

### 2.1 Every agent version has a contract

| Part | What it is | Enforced where |
|---|---|---|
| **Input schema** | JSON Schema for what the agent needs, for example `{ "invoiceUrl": string, "vendor": string }` | Workflow save and promotion check the node's bindings against it; at run time the bound input is validated before the model is called. |
| **Output schema** | JSON Schema for the `result` the agent must return, for example `{ "invoiceNumber": string, "total": number, "lines": [...] }` | The model must answer in that shape (2.3); the platform validates it before the step succeeds. |
| **Instructions** | as today, or a pinned prompt version (`build-prompt-library`) | |
| **Tools** | as today, pinned tool versions (each tool is a connector operation, ADR 0001) | |

**Rules:**
- Schemas are part of the published version: immutable and pinned.
- Changing a schema in a way that breaks existing callers needs a new version, and the promotion gate catches workflows still bound to the old shape.
- Agents without schemas keep working, treated as `{ text: string }` in and out, so nothing already published breaks.

### 2.2 One output envelope for every agent

Every agent step returns the same envelope, so workflows handle all agents the same way:

```json
{
  "status": "succeeded | needs_review | failed",
  "result": { /* matches the agent's output schema; present when status is succeeded or needs_review */ },
  "summary": "one or two sentences for people and step details",
  "artifacts": [ { "name": "orders.csv", "ref": "artifact://...", "rows": 834, "format": "csv" } ],
  "evidence": [ { "kind": "screenshot | trace | query | source", "ref": "artifact://...", "note": "..." } ],
  "issues": [ { "code": "FIELD_MISSING", "message": "...", "field": "total" } ],
  "confidence": 0.0
}
```

**Fields:**
- `status`: drives workflow branches:
  - `needs_review` is how an agent says "I'm not sure", so a workflow can route to a human approval;
  - `failed` uses the existing failure categories.
- `artifacts`: large data is passed **by reference**: a data set, a downloaded file, an extracted table (ADR 0001, artifact store). The next step binds the reference, never the whole data.
- `evidence`: what the agent looked at or did, for audit and step details.
- `usage` (tokens, cost) is recorded by the platform, not returned by the agent.

### 2.3 How structured output is enforced

**Mechanism:** the Harness gives the model a final **`submit_result` tool** whose input schema is the envelope with the agent's output schema inside. This works the same with Anthropic and OpenAI tool calling, which the platform already supports. The agent's turn ends only when it calls `submit_result`.

**Validation:**
- The platform validates the submitted envelope against the schema.
- If it fails, the model gets **one** repair attempt with the validation errors.
- If it still fails, the step fails with category `Validation`, which is not retried, matching the owner's no-retry rule for exhausted loops.

**Limits:** `submit_result` counts toward the tool-call caps, and its content is redacted in step details like any output.

### 2.4 How workflows stitch agents together

**Bindings are typed:**
- `{{nodes.extract_invoice.output.result.total}}`
- `{{nodes.fetch_orders.output.artifacts[0].ref}}`
- Studio offers fields from the upstream node's output schema, and flags type mismatches.

**Validation and branching:**
- The promotion gate checks every agent node's bound inputs against its input schema, for required fields and types: issue `AGENT_INPUT_MISMATCH`.
- Branch on `status` (and on result fields) with the existing condition nodes.

**Deterministic steps first:**
- Use plain tool steps (`toolkit.action`, for example a query, an HTTP call or a browser action) when the work is mechanical.
- Use an agent only where judgement is needed: deciding what to do, reading unstructured content, choosing between options.
- This is cheaper, faster and more reliable. Templates and help pages teach it.

**Human approval** stays a workflow node. Agents ask for review through `needs_review`; they never approve anything themselves.

### 2.5 The starter set (minimum to stitch real workflows)

**What they are:**
- Shipped as **tenant templates**. A tenant Admin copies a template into the tenant catalog, picks its connections and model alias, and publishes it with the usual maker-checker rule.
- Templates use the contract above and are versioned like everything else.
- A template becomes available only when the engines it needs exist (ADR 0001 registration). Until then it shows as Planned.

| # | Agent template | Purpose | Needs | Input → output (shape) |
|---|---|---|---|---|
| 1 | **Data Fetcher** | Answer "get me X" from one or more connected sources (relational, Mongo, files, APIs); combine and filter | Data engines and connections | `{ question or parameters }` → `result: { columns, rowCount, sample }`, `artifacts: [dataset]` |
| 2 | **Web Navigator** | Reach a goal in a website: log in, find a page, fill a form, download a file, read values | Browser engine (Playwright) | `{ goal, startUrl, fields? }` → `result: { values or confirmation }`, `artifacts: [downloads]`, `evidence: [screenshots]` |
| 3 | **Document Extractor** | Pull typed fields out of text, a downloaded document or an email body into a given schema | Model only; file read | `{ documentRef or text, targetSchema }` → `result: { fields per targetSchema }` |
| 4 | **Classifier / Router** | Put an item into one of N categories, with a reason, so the workflow branches | Model only | `{ item, categories[] }` → `result: { category, reason }` |
| 5 | **Validator** | Check data or another agent's result against rules or a reference; pass, fail or needs review with reasons | Model plus optional data tools | `{ subject, rules or reference }` → `result: { verdict, findings[] }` |
| 6 | **Summarizer / Reporter** | Turn results into a summary, report or message for people (a notification body, an approval context) | Model only | `{ inputs, audience, format }` → `result: { title, body }` |
| 7 | **Mainframe Operator** (later) | Navigate 3270 screens to read or look up records | Mainframe engine (not yet planned as a chunk) | `{ goal, keys }` → `result: { fields }`, `evidence: [screen captures]` |

**Starter tools,** generated from the engines' operations as tenant templates:
- query or read for each data connection;
- HTTP operations from imported APIs;
- the browser operations;
- read artifact;
- a **transform** step (JSON mapping, no model, deterministic) to reshape one step's output into the next step's input when the field names differ.

### 2.6 Example workflows built from the set

**Invoice intake:**
1. Trigger (schedule).
2. Web Navigator: download new invoices from the supplier portal.
3. Document Extractor, once per invoice.
4. Validator: compare with the purchase order fetched by the Data Fetcher.
5. Branch:
   - `needs_review` or amount above the limit → Approval;
   - otherwise continue.
6. Summarizer → notify.

**Order reconciliation:**
1. Data Fetcher (orders database) and Data Fetcher (payments API), running in parallel.
2. Validator: match them and list the differences.
3. Summarizer: produce a daily report → notify, with the differences file as an artifact.

**Support triage:**
1. Queue item.
2. Classifier / Router: decide the category.
3. Branch by category:
   - Data Fetcher for the account history;
   - or Web Navigator for the status page.
4. Summarizer: draft the reply.
5. Approval → send.

## 3. Consequences

**Benefits:**
- Workflows can read, branch on and pass agent results safely.
- Mismatches are caught at promotion, not at run time.
- Large data stays out of model context.
- One envelope makes approvals and step details uniform.
- Templates give tenants working agents on day one without writing prompts from scratch.

**Costs:**
- Schema editors in Agent Hub.
- Typed binding support in Studio.
- The `submit_result` mechanism and validation in the Harness.
- Template maintenance as engines evolve.

**Compatibility:** existing schema-less agents keep working (`{ text }`). Existing `agent.invoke` nodes keep their free-text `TaskInput` until migrated.

## 4. Delivery plan (proposed chunks)

1. **`build-agent-contracts`:**
   - input and output schemas on agent versions (migration);
   - the envelope;
   - `submit_result` with one repair attempt;
   - typed bindings in Studio;
   - the promotion gate check (`AGENT_INPUT_MISMATCH`);
   - the deterministic **transform** node;
   - help pages.

   **It does not depend on the connector engines**, so it can start as soon as there is a free slot; agent sharing and the prompt library build on it. Security depth: threat note (schema validation, injection through results).
2. **`build-starter-agents`:**
   - the templates mechanism (copy, configure, publish);
   - templates 3 to 6 first, since they need only the model;
   - then 1 (after the data engines) and 2 (after the browser engine);
   - each with a test fixture and an example workflow;
   - template 7 when a mainframe engine exists.

   Security depth: threat note.
3. Later: a **mainframe engine** chunk (`build-mainframe-engine`, TN3270) to unlock template 7. Not scheduled until the owner asks.

## 5. Open questions for the owner

1. **Starter agents:** are these six (plus Mainframe Operator later) the right minimum? Anything to add, such as an "Email Reader", or remove?
2. **Templates:** copied per tenant (tenant owns and edits its copy), or shared read-only and updated by the platform? Proposed: copied, so tenants control versions and keys.
3. **`needs_review` routing:** should the platform route automatically to an Approval node when an agent returns `needs_review`, or should workflow authors always wire it explicitly? Proposed: explicit wiring, with a Studio warning when it's left unhandled.
4. **Confidence scores:** keep `confidence` in the envelope (model-reported and not calibrated), or drop it to avoid false precision? Proposed: keep it optional and label it as model-reported.
5. **Order:** run `build-agent-contracts` next in the queue, ahead of agent sharing and the prompt library, which both benefit from it?

## 6. Owner decisions (2026-11-15)

1. **Starter set:** the six agents are the minimum. **Mainframe is skipped for now** (owner, 2026-11-15): there is no mainframe to validate against, so there is no mainframe engine, no Mainframe Operator template and no mainframe catalog entries until the owner reopens it.
2. **Templates are copied per tenant**, and so is everything a tenant owns: the tenant controls its own versions and keys. **Moving definitions between tenants and between environments** (agents, tools, connectors, prompts, workflows) is a separate topic, still to be discussed.
3. **`needs_review` is wired explicitly by workflow authors**, only where they need it. There is no automatic routing (Studio may warn when it's left unhandled). **Human-in-the-loop is a larger topic, planned later:** approvals with author-defined forms, inputs and outputs, and workflow routing based on the approval's output, instead of a plain approve or reject.
4. **Confidence:** keep it, optional and labelled as model-reported.
5. **Order:** `build-agent-contracts` runs **after the engines** (data engines, MCP and browser), followed by `build-starter-agents`. Both come before `build-nl-data-query`.
6. **A2A (Agent2Agent):** not built now. Agent contracts and catalog descriptors are shaped so an A2A Agent Card export is a mapping later: name, description, skills from the input and output schemas, input and output modes, artifacts. A2A interop is a later owner discussion, when the system matures (`build-capability-catalog-and-assistant` documents the field mapping).
