---
name: build-agent-contracts
description: Tier 10 — typed agent contracts (ADR 0002): input and output JSON Schemas on agent versions, one output envelope, structured output through a submit_result tool with one repair attempt, typed bindings in Studio, an AGENT_INPUT_MISMATCH promotion check, and a deterministic transform node.
---

# Build: Agent Contracts

## Tier & dependencies
- Tier: 10
- **Order (owner, 2026-11-15):** after the engines (`build-data-engine-relational`, `build-data-engine-documents-files`, `build-mcp-connector`, `build-browser-engine`), then `build-starter-agents`, both before `build-nl-data-query`.
- Security depth: **threat note** (schema validation, injection through agent results, redaction of results).
- Depends on: `build-agent-invoke`, `build-agent-tool-calling`, `build-library-console`, `build-connector-framework` (artifact references)
- Run by the **Backend Architect**. Builders: **Data Dev**, **Backend Dev**, **UI Dev**. **Security Engineer**, **QA Engineer**. At most two revision cycles.

## Source of truth
`docs/architecture/decisions/0002-agent-contracts-and-starter-agents.md` (accepted). Section 6 holds the owner decisions.

## Deliverables
1. **Schemas on agent versions:**
   - nullable `InputSchemaJson` and `OutputSchemaJson` on `agents.AgentVersions` (next free migration);
   - immutable once published (existing trigger);
   - validated as JSON Schema at save;
   - no secrets (existing secret-content rule);
   - agents without schemas keep working as `{ text }` in and out.
2. **Envelope:** `status` (succeeded, needs_review, failed), `result`, `summary`, `artifacts[]` (artifact references), `evidence[]`, `issues[]`, optional `confidence` (labelled model-reported). One shared JSON Schema; the agent's output schema sits inside `result`.
3. **Structured output:**
   - the Harness adds a final `submit_result` tool whose input schema is the envelope, for both Anthropic and OpenAI;
   - the turn ends on `submit_result`;
   - validation, then **one** repair attempt with the errors, then failure as `Validation` (not retried);
   - `submit_result` counts toward the caps;
   - the result is redacted in step details.
4. **Input validation:** at run time the bound input is validated against the input schema before the model is called (failure: `Validation`).
5. **Typed bindings in Studio:** field pickers from the upstream node's output schema (`output.result.*`, `output.artifacts[n].ref`, `output.status`), type-mismatch warnings, and a warning when a node's `needs_review` is left unhandled. **No automatic routing:** authors wire it explicitly (owner).
6. **Promotion gate:** `AGENT_INPUT_MISMATCH` when an agent node's bindings miss required fields or have incompatible types. Pinned-version schema changes are caught there.
7. **Transform node:** a deterministic JSON mapping (no model) from one step's output to the next step's input, with a schema-aware editor in Studio, validated at save and promotion. Replay-safe (runs as an activity or pure function).
8. **Agent Hub:** input and output schema editors (form plus JSON) on the agent editor; the schema shown on version diffs. Help pages.

## Definition of done
- Real-database and Harness tests:
  - schema save and validation;
  - immutability;
  - envelope validation;
  - the repair attempt and then failure with no retry;
  - caps counting;
  - backward compatibility for schema-less agents;
  - the promotion check;
  - the transform node;
  - redaction.
- Studio component tests for bindings and warnings.
- Replay test: a resumed run keeps the pinned schemas.
- Full suites pass; Security Engineer threat note and sign-off; QA review.

## Do not
- Do not route `needs_review` automatically.
- Do not pass artifact contents into the model (references only).
- Do not change HITL approvals. Human-in-the-loop forms are a later owner discussion.

## Isolation
- Branch `feat/agent-contracts`, worktree `C:\wt\contracts`, database `AgentPlatformContracts`, ports 77xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Specialists in the foreground. Status docs not edited on the branch.
