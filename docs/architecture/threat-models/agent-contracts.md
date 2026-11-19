# Threat note: agent contracts (`build-agent-contracts`)

<!-- File: agent-contracts.md. Security review and threat note for the agent contracts chunk (ADR 0002): the BCL JSON Schema subset
     validator, input and output schemas on agent versions (migration 0048), the submit_result tool and result envelope, the
     data.transform node and JSON mappings (InputBindings), promotion checks and the Studio schema editors. Written by the Security
     Engineer after build, as an adversarial review of the code on branch feat/agent-contracts. Every mitigation names the file and
     the test that proves it; findings are numbered S1..S9 and carry a severity. Concise by design; the style follows
     connector-framework.md. -->

- **Reviewed:** commits 123cbc9a..f29b95c7 against master 65cc2d9c, plus one added test file and one added test method (see section 8).
- **Verdict:** **Needs fixes at review; S1 to S7 and S9 fixed in revision 1, S8 is an owner question**. See section 9.

## 1. Assets

| Asset | Why it matters |
|---|---|
| Runner CPU and DTF history size | The validator runs inside activities; a stuck or slow validation stalls the run worker; results are stored in orchestration history. |
| Tenant data in agent input and result | Invoice, vendor and bank data flow through schemas, envelopes, step details and run history. |
| Credentials and other nodes' outputs | Reachable only through bindings; contracts must not widen what a binding can read. |
| Artifact store (tenant, run, project scoping) | `artifacts[].ref` is model-controlled text that later becomes a binding. |
| Downstream trust in a typed result | A validated result is treated as data a later node, approval or webhook uses. |
| Published agent version (frozen schemas) | The contract a workflow was promoted against. |

## 2. Trust boundaries

1. **Author to platform:** a schema, a mapping and an `OutputSchemaJson` are author-supplied text (needs `agents.manage`; publish is maker-checker).
2. **Model to platform:** `submit_result` arguments and every tool result are untrusted, model-controlled data.
3. **Upstream data to downstream node:** a result string is untrusted when a mapping puts it into the next agent's input, an approval, a webhook or a decision.
4. **Platform to Console:** schema titles, descriptions and result content are rendered in the browser.
5. **Runner to Gateway:** step output goes through `RunPayloadRedactor` before any response.

## 3. Threats, mitigations and residual risk

Tags: S spoofing, T tampering, R repudiation, I information disclosure, D denial of service, E elevation of privilege.

| # | Threat | Tag | Mitigation present (file, test) | Residual |
|---|---|---|---|---|
| T1 | ReDoS through schema `pattern` | D | `RegexOptions.NonBacktracking`, 512-char cap, 250 ms timeout, lookaround and back-references refused (`JsonSchemaValidator.TryCompile`; `UnsafePattern_IsRefused`, `CatastrophicPattern_RunsInLinearTime`, probe `LargeCountedPattern_IsBounded`, `ManyPatterns_AreBounded` pass). | Patterns recompile on every `Validate` call (twice: document check and run). Low. |
| T2 | Deep or huge schema | D | 64 KB, depth 24, 2000 nodes, 200 properties, 32 branches, 256 enum values (`JsonSchemaLimits`; `OversizedSchema_IsRefused`, `DeeplyNestedSchema_IsRefused`, `TooManySubschemas_IsRefused`). | None. |
| T3 | `$ref` loop | D | Apply-depth cap 128, pure-ref loop refused (`ReferenceLoops_AreRefusedOrBounded`). | See T4. |
| T4 | **Amplification through refs and combinators** (a DAG of `allOf`/`anyOf` that refers to the next level twice, 40 levels, about 100 subschemas, is 2^40 applications on a valid one-character instance) | D | **None.** Caps bound depth, not total work. Fixed: per-call work budget (10,000 + 10 per instance byte applications), fail closed; probes now run. | **Blocking, S1.** |
| T5 | Remote, file, `$id`, `$anchor`, `$dynamicRef` references | I, E | Only `#` and `#/...` accepted; the keyword list is closed and refuses everything else with an error (`BadReference_IsRefused`, `UnsupportedKeyword_IsRefused`). Nothing reads a file, URL or clock. | None. |
| T6 | Hostile instance: depth, size, numeric edge cases | D, T | Instance 512 KB and depth 32; error cap 20. Probes pass: `1e999`, `-1e999`, `1e400` and a 39-digit mantissa do not bypass `maximum` or `minimum`; `multipleOf` with `1e-300`, `0.1` and a number above decimal range does not throw (`HostileSchemaTests`). | None. |
| T7 | Duplicate keys in an instance (validator and consumer disagree) | T | `System.Text.Json` is used by both the validator and the envelope reader (last wins); probe `DuplicateKeys_AreDeterministic` and executor probe `DuplicateKeyInResult_DoesNotCrashTheExecutor` pass. | None. |
| T8 | `pattern` with `$` accepts a trailing newline (.NET semantics; JSON Schema is ECMA-262) | T | **None.** `^[A-Z]{3}$` accepts `"USD\n"`. Probe `PatternDollar_DoesNotAcceptTrailingNewline` (skipped, S2). The envelope's own artifact-ref pattern has the same property but is saved by the exact-length check in `TryReadArtifactId`. | **Blocking, S2:** a newline in a validated field can reach a webhook title, an email header or a log line that the author believed was constrained. |
| T9 | Instance values echoed in errors (secret leak) | I | Messages use schema text and fixed text only; `enum` and `const` previews are the schema's own values; `output.validationErrors` lists paths (`Messages_NeverEchoInstanceValues`, `InvalidTwice_FailsValidation_AfterOneRepair`). | Property NAMES of the instance appear in paths (S3). |
| T10 | Raw instance property names in paths and failure messages (control characters, log forging, prompt injection into the repair message) | I, T | Names are cut to 64 characters (`Cap`) but control characters are not removed. Probe `InstanceKeys_InPaths_AreSafeText` (skipped, S3). Messages go to the model as JSON (escaped), to step output (JSON) and into `NodeResult.ErrorMessage`, which the Runner logs. | Low, S3. |
| T11 | `{{...}}` in a result string re-resolved as a binding (second pass) | I, E | `MappingEvaluator` is single pass and inserts resolved values verbatim; the orchestrator stores `<key>Resolved`; the executors refuse a mapping that holds bindings but arrives unresolved (`BindingTemplate.ContainsBinding` check in `AgentInvokeNodeExecutor.TryBuildStructuredInput` and `DataTransformNodeExecutor`); test `MappingAndTransformTests` line 104 (note holding `{{assets.Key}}`) and credential assets refused by `BindingResolver`. | None new. |
| T12 | Result data steering control flow, approvals, webhooks, decisions | T, E | Result is data only: no node type evaluates it as an expression; decision and webhook fields use the existing single-pass resolver; `needs_review` and `failed` are explicit statuses, nothing routes automatically. | **Accepted A1:** a model-controlled string reaches approval context, webhook text and a decision `Field` exactly as any upstream output did before; schema constraints (enum, pattern, length) are the author's tool to narrow it. |
| T13 | Prompt injection: input as instructions | T | Structured input is sent as the JSON text of the validated object, alone, as the user message; the system text is the author's instructions plus a fixed contract paragraph (`AgentInvokeNodeExecutor`; test `ValidSubmission_ExposesTheEnvelope...` asserts the exact user message). The model cannot grow its own tool set; `submit_result` is the only added tool. | **Accepted A2:** string fields of the input (for example scanned page text) are untrusted content inside the JSON; the defence is output validation and human review, not filtering. |
| T14 | Forged or foreign `artifacts[].ref` | I, E | `ValidateSubmissionAsync` requires every ref to be a valid GUID (`TryReadArtifactId`, exact length 36) and `IsRunArtifactAsync` requires tenant, run and project to match, with the same message for missing and foreign (`ArtifactReferences_MustNameThisRunsArtifacts`). A later `artifactRef` binding goes through `ResolveSummaryAsync`, which repeats the tenant and run checks. `DisabledArtifactContentReader` returns null, so a disabled store refuses every ref (fail closed). `evidence[].ref` is free text (500 chars) and is never dereferenced. | If the reader or attribution service were not registered (both optional constructor parameters) refs would be accepted unchecked (S6, hardening). |
| T15 | Secret-like content in schemas (names, `default`, `examples`, `enum`, `const`) | I | `SecretLikeContent.FindPaths` walks every string and key in the schema before the document check, with masked paths (`ContractSchemaProblems`; `AgentContractSchemaValidationTests`). | A plain low-entropy secret value (for example `hunter2`) in a `default` has no shape to detect. Residual, accepted A3. A `data.transform` node's `OutputSchemaJson` and `Mapping` literals are graph properties and are not scanned (S7, hardening). |
| T16 | Redaction of result and envelope in step details and history | I | `RunPayloadRedactor` is JSON-aware over the whole output (sensitive key names replaced, every string and number filtered, nested JSON strings unwrapped, fail closed on depth), so `result`, `summary`, `issues`, `evidence`, `artifacts` and the `InputBindingsResolved` property are covered; test `RunStepDetailsTests.GetStepDetails_AgentEnvelopeResult_IsRedacted_ButKeepsOrdinaryFields` (email, api key, password, bearer and token values removed). | The unredacted envelope is stored in DTF history and the node output (as every node output is today); redaction is at read time. Accepted A4. A secret that has no recognizable shape and sits under an innocuous key survives. |
| T17 | Telemetry and logs carry result, schema, run ids | I | None of the new code adds a span attribute or metric label; new log lines carry node id, agent name, version number, counts only (`ResultContent_IsNeverLogged`). The Harness warning logs run id and node id as log fields (existing convention for logs, not spans). | None. |
| T18 | Who may save or publish schemas; frozen after publish | E, T | Save needs `agents.manage` through `CatalogCallerGuard`; publish keeps maker-checker (the 0049 trigger body keeps every earlier comparison and adds both schema columns to the content-unchanged check 50322; any update of a Published row is refused, 50321). Publish re-validates the schemas (`AgentCatalogWriter`). Schemas are read from the pinned version row for the run's tenant, so a replayed run keeps its schemas (`AgentContractSchemasSqlTests`). | The maker-checker rule is unchanged: it is not triggered by a schema change alone, because it keys on tool side effect and credential scope (S8, hardening: an output-schema widening on an agent that has no write tools publishes without a second person). |
| T19 | Input validated before the model is called | D | Executor validates first, returns Validation with zero model calls (`InvalidInput_FailsBeforeAnyModelCall`). | None. |
| T20 | `submit_result` name collision and cost loop | E, D | Pinned tool named `submit_result` on an agent with an output schema is refused at run time (`ReservedToolName_IsRefusedForAnAgentWithAnOutputSchema`); the Harness checks the submit name after the cap and malformed tests, never dispatches it, counts it toward both caps and the iteration limit, and allows exactly one repair (text answer or invalid submission each use it) (`SubmitResult_CountsTowardTheToolCallCaps`, `InvalidTwice_...`, `TextInsteadOfSubmit_...`). Several `submit_result` calls in one response end at the second failure. | The collision is not caught at publish (S9, hardening). |
| T21 | Replay safety of `data.transform` | T | Pure function of properties; no clock, I/O or randomness; resolution happens in the orchestrator from journaled outputs (`DataTransformNodeExecutor`; `MappingAndTransformTests`). `agent.invoke` is not idempotent, as before. | None. |
| T22 | `MappingResolved` or `InputBindingsResolved` authored in a graph | T | The executor takes the resolved copy when present, so an author who writes the property directly makes execution differ from the `Mapping` a reviewer sees; they still cannot read anything a binding could not, and the result is still validated (S5, hardening). | Low. |
| T23 | Prototype pollution and XSS in the Console schema code | T, E | `schemaPaths.ts` uses `Map` and `Object.entries`; `JSON.parse` creates own `__proto__` keys, so no global prototype is reached; no `dangerouslySetInnerHTML` or `innerHTML` anywhere in the new code, `MarkdownView` renders text only. `setInputField` in `inputBindings.ts` assigns `next[name]` on a plain object and tests `key in next`, so a field named `__proto__` is silently dropped and `constructor` or `toString` are treated as present (S4, cosmetic, no cross-object effect). | Low. |
| T24 | Failed envelope carries an unvalidated `result` | T | `ResultEnvelopeSchema.Validate` skips the output schema when status is failed; the node fails (ToolFailure) and the result is exposed in step output only. | Accepted A5: up to 512 KB of untyped data on a failed step; redacted at read. |
| T25 | Dependencies | E | `git diff 65cc2d9c..HEAD -- '*.csproj' '*package*.json'` shows only project references and links to a new BCL-only project (`AgentPlatform.AgentContracts.Domain`, no package, no project reference) and shared test fixtures. No NuGet or npm package added. | None. |

## 4. Findings

Ranked. "Left" means not fixed by this review (code defect, not a one-liner).

1. **S1, blocking, High.** Schema application has no total-work budget. `JsonSchemaValidator.Run.Apply` caps depth (128) but a DAG of references or combinators multiplies work: 40 levels of `allOf: [ref next, ref next]` (under 100 subschemas, well under every document cap) did not finish in 5 seconds for a one-character instance; a 32-branch `anyOf` chain five deep behaves the same. The schema is author-supplied and runs in the Runner on every input and every `submit_result`, so a mistaken or hostile published schema stalls an activity thread with no timeout (a `Task.Run` probe keeps burning CPU after the test gives up). Fix: add an application counter to `Run` (for example 10,000 `Apply` calls per `Validate`), and on exceeding it return one error "the schema is too expensive to check this value" (fail closed); keep scratch lists for `anyOf`, `oneOf` and `not` in the same counter. Also reject at document check time a reference graph whose expanded size exceeds a bound (optional). Tests added and skipped: `ReferenceDag_Amplification_IsBounded`, `WideCombinatorFanOut_IsBounded`. **Fixed in revision 1 (see commit).**
2. **S2, blocking, Medium.** `pattern` uses .NET `$`, which also matches before a final `\n`. `^[A-Z]{3}$` accepts `"USD\n"`; any author-trusted constraint (currency, id, e-mail-like field) can carry a newline into a notification title, a header-like webhook field or a log line. Fix: before compiling, rewrite an unescaped `$` outside a character class to `\z` (and `^` is fine), or reject patterns containing `$` unless rewritten, and document it in the validator header; also apply to `ResultEnvelopeSchema.ArtifactRefPattern`. Test added and skipped: `PatternDollar_DoesNotAcceptTrailingNewline`. **Fixed in revision 1 (see commit).**
3. **S3, Low.** Instance property names are echoed in error paths (`additionalProperties`, nested paths) after a 64-character cut but with control characters intact. They reach the repair message to the model (JSON-escaped), step output (JSON) and `NodeResult.ErrorMessage` (logged). Fix: in `Cap`, replace characters below U+0020 and U+007F with `?`. Test added and skipped: `InstanceKeys_InPaths_AreSafeText`. **Fixed in revision 1 (see commit).**
4. **S4, Low (cosmetic).** `inputBindings.ts` `setInputField`: use `Object.hasOwn(next, key)` instead of `key in next`, and ignore names `__proto__`, `constructor`, `prototype`. No global pollution is possible. **Fixed in revision 1 (see commit).**
5. **S5, Low.** A graph that authors `MappingResolved` or `InputBindingsResolved` directly makes the executor run something other than the visible `Mapping`/`InputBindings`. Fix: have `GraphStructuralValidator` reject authored properties that end in `Resolved` for these two node types. **Fixed in revision 1 (see commit).**
6. **S6, Low (hardening).** `AgentInvokeNodeExecutor.ValidateSubmissionAsync` skips the artifact check when `_artifactReader` or `_runAttribution` is null. DI registers both, so production is fail closed, but a host that omits them accepts unchecked refs. Fix: when `artifacts` is non-empty and either dependency is null, add the same "does not name an artifact of this run" error. **Fixed in revision 1 (see commit).**
7. **S7, Low (hardening).** `data.transform` `OutputSchemaJson` is checked as a schema at promotion (TRANSFORM_OUTPUT_SCHEMA_INVALID) but not through `SecretLikeContent`. Fix: apply it at promotion. **Fixed in revision 1 (see commit).**
8. **S8, Low (policy question for the owner, not a code slip).** Changing only an agent's input or output schema does not need a second person to publish. If the owner wants a schema change treated like a tool change, extend the 50324 condition or the application rule; today the schema is frozen and visible in the review diff (`versionDiff.ts`), which is the only control. **Escalated as a question.**
9. **S9, Low (hardening).** Reserved tool name `submit_result` is refused at run time only. Fix: refuse it in `ValidateAgentDraft` when the draft has an output schema and a pinned tool uses that name. **Fixed in revision 1 (see commit).**

No spec-level security gap was found. S8 is a policy decision, not a spec defect.

## 5. Accepted risks

- A1 Model-controlled strings reach approvals, webhooks and decisions (as upstream output always did).
- A2 Untrusted text inside a structured input is not filtered; output validation and review are the control.
- A3 Low-entropy secrets in schema `default`/`examples` cannot be detected by shape.
- A4 The envelope is stored unredacted in orchestration history; redaction is at read.
- A5 A failed envelope's `result` is untyped.
- A6 `confidence` is model-reported, not calibrated (documented in ADR and Help).

## 6. Security-sensitive actions for `build-platform-audit`

The shared audit component does not exist yet; these must be recorded (actor, tenant, project, object ids, before and after hashes, never schema or result content):

1. Agent draft saved with a changed `InputSchemaJson` or `OutputSchemaJson` (record schema hash before and after, and the agent and version id).
2. Agent version published with schemas (record both schema hashes and the publisher; this is the frozen contract).
3. Agent schema rejected by the secret-like content rule (record the masked path count, never the content).
4. Agent schema rejected as an unsupported or hostile schema (keyword refused, size or pattern cap).
5. `data.transform` node added, removed or its `Mapping` or `OutputSchemaJson` changed in a workflow draft (hash of the mapping), and at promotion the issue codes AGENT_INPUT_MISMATCH, TRANSFORM_MAPPING_INVALID, BINDING_NODE_NOT_UPSTREAM, TRANSFORM_OUTPUT_SCHEMA_INVALID.
6. `agent.invoke` `InputBindings` changed (which node outputs it now reads).
7. At run time: agent input rejected by the input schema (Validation, zero model calls), `submit_result` rejected and repaired, `submit_result` invalid after repair (run failed), text-instead-of-result, schema-cost refusal (after S1 is fixed), result submitted with status `needs_review` or `failed`, an `artifacts[].ref` refused as not this run's (possible probing), reserved-name collision, a mapping failure in `data.transform` or `InputBindings`.
8. Any change of the tenant's tool-call caps that affects `submit_result` (existing action, now also gates the contract loop).

## 7. What I could not verify

- Behaviour with a real model and provider (no key here): only the scripted model was exercised, so whether a real model can be steered into a valid but malicious `result` is untested (residual A1, A2).
- Studio rendering of schema titles and descriptions in the browser: verified by code search (no HTML sinks) and not by running the Console.
- Orchestrator-side `NodeBindings.ResolveForNode` was read in the diff, but the approvals, notification and decision consumers of `output.*` were not read end to end; the single-pass property is verified for `MappingEvaluator` and `BindingResolver` only.
- Real memory use of NonBacktracking for patterns near 512 characters beyond the two probes written.
- The Console Vitest suite was not run (outside this review's scope).

## 8. Tests run and added

- Added `tests/AgentPlatform.AgentContracts.Tests/HostileSchemaTests.cs` (15 test cases: 11 pass as regression guards for T1, T6, T7; 4 are skipped probes that document S1 (two tests), S2 and S3 and must be un-skipped by the fix).
- Added `AgentContractsExecutorTests.DuplicateKeyInResult_DoesNotCrashTheExecutor` (passes).
- Counts after this review: AgentContracts.Tests 146 passed, 4 skipped; AgentCatalog.Tests (contract filter) 28 passed; AgentRunner.Tests (AgentContracts, MappingAndTransform, NodeTypeDescriptor filters) 43 passed; AgentHarness.Tests (ResultSubmission) 13 passed; WorkflowRegistry.Tests (contract filters) 33 passed; WebApiGateway.Tests (RunStepDetails) 45 passed. Database: `AgentPlatformContracts`. The full AgentRunner suite was not run in this review.

## 9. Sign-off

**Needs fixes.** Blocking: S1 (no work budget in the validator) and S2 (`$` accepts a trailing newline). After those two are fixed and the four skipped probes pass un-skipped, this review would sign off as Approved; S3 to S9 may follow as hardening.
