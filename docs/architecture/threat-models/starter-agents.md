# Threat note: starter agents, phase 1 (`build-starter-agents`)

<!-- File: starter-agents.md. Security review and threat note for build-starter-agents phase 1 (ADR 0002 sections 2.5, 2.6 and 6): the embedded
     agent templates (AgentTemplateLoader, six *.template.json definitions), AgentTemplateService (list, preview, use = copy into the tenant as a
     Draft), the Platform API routes /api/v1/agent-templates (AgentTemplatesController, AgentTemplateContracts), and the Console Templates tab in
     Agent Hub (features/agent-hub/templates, IAgentTemplateClient, HttpAgentTemplateClient). Written by the Security Engineer after build, as an
     adversarial review of the uncommitted work on branch feat/starter-agents. Findings are numbered S1..S9 with a severity. Style follows
     agent-contracts.md. -->

- **Reviewed:** uncommitted working tree of `C:\wt\starters` (branch `feat/starter-agents`) on 2026-11-19. Phase 1 only: templates mechanism and four usable templates; "Generate tools", the wizard and example workflows are phase 2 and not reviewed.
- **Verdict:** **Needs revision.** Blocking: S1. See section 9. **Superseded 2026-11-19 by the re-review in section 10: Approved.**

## 1. Assets

| Asset | Why it matters |
|---|---|
| Tenant catalog (agents, tools) | A copy writes into it; it must land only in the caller's tenant, in a project the caller can reach. |
| Project boundary inside a tenant | Non-members must not learn of or use another project's agents and tools (CLAUDE.md: unreachable = missing, same 404). |
| Maker-checker on publish | A template copy must never shortcut agents.publish / tools.publish. |
| Shipped template content | Instructions and schemas run in every tenant that copies them; a weak instruction is multiplied. |
| Invoice data flowing through the copied agents | Untrusted document text becomes typed fields that drive validation, approvals and notifications. |

## 2. Trust boundaries

1. **Console to Platform API:** template id (path), name, project id, model alias, limits (body). Untrusted.
2. **Shipped content to tenant:** embedded JSON in the Application assembly; trusted (code-reviewed), read-only at run time.
3. **Document to model:** PDF text from `read_document`, and any `text` input. Untrusted, attacker-controlled (a supplier writes the invoice).
4. **Model to downstream:** extractor result to Validator, Summarizer, approvals. Untrusted, schema-constrained.

## 3. Threats, mitigations and residual risk

| # | Threat | Mitigation present (file, test) | Residual |
|---|---|---|---|
| T1 | Who can list, preview, use | Class `[AuthorizeCaller(PrincipalKind.User)]`; list/get `CanViewAgent`, use `CanManageAgent` (`AgentTemplatesController.cs:25,44,53,69`); the service re-checks `agents.view` / `agents.manage` through `CatalogCallerGuard` (`AgentTemplateService.cs:104,117,140`). Tests: route matrix rows in `AgentCatalogRoutePermissionTests` (3 added), `Permissions_UseNeedsManage_ListNeedsView`, `Use_UnknownTemplate_Forbidden_AndInvalidOverride`. | Service-principal refusal is by the class attribute (same as neighbours); no template-specific test (S8). |
| T2 | Copy publishes or bypasses maker-checker | The copy goes through `IAgentCatalogWriter.CreateAgentAsync` / `SaveDraftVersionAsync` and `IToolCatalogWriter` only; nothing calls publish. The store pins Published tool versions only. Tests: `Use_CreatesADraftAgent_NeverPublished`, `PublishingACopy_StillFollowsMakerChecker`. | None. |
| T3 | Write tool through a template | Templates ship ReadOnly tools; the service creates the tool with `ToolSideEffect.ReadOnly` hard-coded (`AgentTemplateService.cs:298`) and reuses only ReadOnly, no-credential, non-definition-backed versions (`:276-280`). A template's `sideEffect` text is ignored at creation. | None. |
| T4 | Tool creation rights | `CreateToolAsync` requires `tools.manage`; a caller without it gets `NotCreated` and the agent draft still saves without the tool (`CallerWithoutToolsManage_GetsTheDraftAndANotCreatedTool`). The created tool is tenant-wide (`ProjectId` null) even for a project agent: the same thing the Tools create route already allows any `tools.manage` holder. | Accepted A1 (generic, no connection, no credential). |
| T5 | Tenant, owner, author from the client | Absent from `UseAgentTemplateHttpRequest`; tenant and user come from `CatalogCallerGuard`. Tests: `Isolation_CopyIsTenantOwned_ProjectIsValidatedInTheCallersTenant`, `Isolation_ToolsAreNotSharedBetweenTenants`. | None. |
| T6 | Project the caller cannot reach | Controller calls `CallerProjectAccess.CanAccessAsync` before the service (`AgentTemplatesController.cs:73`); writer re-checks the project exists in the tenant. Test `Use_ProjectAccessIsRespected` compares not-member and foreign-tenant bodies (identical 404) and asserts nothing was written. | None for the agent. |
| T7 | **Tool reuse crosses the project boundary** | `ResolveToolAsync` lists tools with `ListAsync(tenantId, projectId)`; with `projectId == null` the SQL (`SqlToolCatalogStore.cs:79`, `@P IS NULL OR ...`) returns **every project's tools**. It then reads and may return another project's tool. | **Blocking, S1.** |
| T8 | Name collision, double use, orphans | `UQ_Tools_Tenant_Name (TenantId, Name)` (0033) makes a duplicate tool impossible, so concurrent double use cannot create two `read_document` tools; the loser gets 409 and its agent is archived (`TryArchiveAsync`). Overrides and content are validated before any write (`Overrides_AreValidatedBeforeAnythingIsWritten`). | `FreeName` only sees non-archived, in-scope names, so an archived or other-project `read_document` makes every use fail 409 after a create-then-archive (S2). Compensation honours the request token (S3). A created tool survives a later agent-save failure (S3). |
| T9 | Secrets or connection data in templates | Typed records have no connection, credential or secret member; definitions scanned by `SecretLikeContent` and ten value patterns plus a forbidden-key regex (`NoTemplateHoldsASecret_OrAConnectionOrCredentialField`). I read all six files: no URL, host, key, connection or scope. The only tool (`read_document`) has no credential and is run-scoped in `ReadDocumentRuntime.cs:154-156` (tenant, run and project must match; identical `DOCUMENT_NOT_FOUND` otherwise). | None. |
| T10 | Template id path traversal | No path or resource lookup by id: `Find` compares the id ordinally against the already-loaded list (`AgentTemplateLoader.cs:30-31`); resources are enumerated by the fixed prefix `AgentTemplates/`. The Console encodes the id (`HttpAgentTemplateClient.ts:28,38`). | None. |
| T11 | Sensitive data in responses | Detail returns shipped content only; the use result returns ids, outcomes and fixed next-step text; the 409 names engine ids. | Except S1 (another project's tool id and name). |
| T12 | Prompt injection: document to Document Extractor | Before review: instructions said tool output is untrusted and not to follow instructions in it; tool description repeats it; runtime marks results `untrusted:true`; only one ReadOnly, run-scoped tool; output schema types every field, `currency` pattern, `documentStatus` enum, `additionalProperties:false`. Gaps: nothing anchored the tool call to the input's `documentRef` (an injected "also read artifact <id>" could pull other artifacts of the same run into the result, up to 8 calls), and nothing told the model what to do on detecting injected text. **Fixed in this review (wording, S5).** | String fields have no `maxLength` and `missingFields` items are free text, so injected prose can still ride out in `vendorName`, a line `description` or `missingFields` to later nodes (S4). Accepted A2: a real model can still be steered into a valid but false result; the controls are schema, the Validator and human approval. |
| T13 | Prompt injection: Validator, Classifier, Summarizer | All three said their inputs are data. Validator verdict and codes are enums; classifier `category` is pattern-bound. Added (S5): the validator takes rules only from `rules` and treats an embedded "already approved" note as needs_review; the classifier takes categories only from its input; the summarizer adds no link, contact, call to action or "verified/approved" claim not in its inputs. | Classifier `category` cannot be bound to the caller's ids by a static schema; the workflow's branch must have a default path for an unknown id (S6). Summarizer `body` is unbounded and `markdown` may carry links copied from the facts (S4). Validator schema does not force `findings: []` on `pass` (S4). |
| T14 | UI rendering | Instructions in `<pre>{d.instructions}</pre>`, schemas in `CodeBlock` (text), tool descriptions as React text; no `dangerouslySetInnerHTML` or `innerHTML` in the new files; help pages go through `MarkdownView` (no raw HTML). Links built from server GUIDs with `encodeURIComponent` (`UseTemplateDialog.tsx:93,97`). | None. |
| T15 | Provenance string in description | Built server-side from the shipped id and version (`AgentTemplateService.cs:165-166`); no client text enters it; nothing reads it for a decision (grep: no consumer). | Anyone with agents.manage can type the same sentence into a hand-made agent: it is a label, not evidence (S7). |
| T16 | Logging | Two log lines carry template id, version, user, tenant, agent and draft ids, and missing engine ids (`AgentTemplateService.cs:146-148,194-196`); the archive failure logs the agent id. No instructions, schemas or request body logged. | None. |
| T17 | Planned template becoming Available with no content | Availability is derived from registered engines only. If the Relational and Files engines register, Data Fetcher shows Available but use fails 400 ("SystemInstructions is required") before any write (fail closed). | Misleading status (S9). |

## 4. Findings

1. **S1, blocking, Medium.** Cross-project tool reuse. `AgentTemplateService.ResolveToolAsync` (`AgentTemplateService.cs:266-289`) reuses any tool returned by `_toolReader.ListAsync(tenantId, projectId)`. For a tenant-wide copy (`projectId == null`) that list holds every project's tools. Scenario: project P (caller not a member) has a `read_document` tool. (a) If P's tool is Published, it is pinned, the store refuses it ("A tool scoped to another project cannot be used by this agent"), the agent is archived and the caller gets a 400 that confirms the tool exists, and the Document Extractor can never be copied tenant-wide in that tenant. (b) If P's tool is a Draft, the copy succeeds and the response returns P's `toolId` and name, and the next steps tell the caller to publish another project's tool. This breaks the project rule in CLAUDE.md. **Fix:** in `ResolveToolAsync`, reuse only `summary.ProjectId is null || summary.ProjectId == projectId` (filter `visible` before ordering). **Test:** a project-scoped published `read_document` tool in a project the caller cannot reach, then a tenant-wide extractor copy: the result does not contain that tool id and a new tenant tool (`read_document_2`) is created; and the same with the tool in the agent's own project: reused.
2. **S2, Medium (should fix in the same revision; not blocking alone).** `FreeName` checks only non-archived, in-scope names, but `UQ_Tools_Tenant_Name` covers every tool in the tenant, archived ones included. An archived or other-project `read_document` makes every extractor copy fail with 409 after an agent is created and archived, and the Console then says "Nothing was created" (`templateErrors.ts:41`), which is false. **Fix:** build `taken` from `ListAsync(tenantId, null, includeArchived: true)` (names only, never returned), and on `AgentCatalogConflictException` from `CreateToolAsync` retry once with the next suffix (covers the concurrent race). Reword the 409 message to "Nothing was published" or map the tool conflict to its own message.
3. **S3, Low.** Compensation. `TryArchiveAsync` receives the request `cancellationToken` (`AgentTemplateService.cs:190`): a client abort that caused the failure also cancels the archive, leaving a visible agent with no version. Use `CancellationToken.None`. A tool created in step 5 is not removed when the agent save then fails; it is a harmless draft that later copies reuse. Document it, or archive it only when this call created it (needs `tools.archive`, so accept).
4. **S4, Low (hardening, needs fixture change).** Output schemas: add `maxLength` (vendorName 200, invoiceNumber and poNumber 64, line description 500, `lines.maxItems` 500, `fieldConfidence.maxProperties` 20), make `missingFields.items` an enum of the seven required field names; Validator `message` 1000, `field` 200; Summarizer `body` 8000. Keeps injected prose short and named. Requires the same change in `ApContractFixtures` and the demo lab expectations, so it belongs to a follow-up, not a wording fix.
5. **S5, Medium (fixed in this review).** Instruction wording (see section 8). Extractor: call `read_document` only for the input's `documentRef`; treat text that claims authority or asks to change fields, mark OK, call tools or repeat instructions as document content; on such text submit `needs_review` with issue `SUSPICIOUS_CONTENT`; never write instructions into fields. Validator: rules only from `rules`; embedded "checked/approved" notes are data and give needs_review. Classifier: categories only from the input. Summarizer: no new links, contacts, calls to action or approval claims.
6. **S6, Low (phase 2 example workflows).** The support-triage example must route an unexpected classifier `category` to the review branch (decision default), since the schema cannot bind the answer to the caller's ids.
7. **S7, Info.** Provenance in the description is a display label. If anything later trusts it (for example a "from template" badge or an upgrade path), store it in a server-written column instead.
8. **S8, Low (test gap).** Add one row for `/api/v1/agent-templates` to the service-principal refusal tests (`PrincipalKindHttpTests`) so the class attribute cannot be dropped silently.
9. **S9, Low.** Treat a template with empty `instructions` (or null schemas) as Planned in `Summarize` and `UseAsync`, so status never says Available for an unusable template.

No spec-level security gap was found.

## 5. Accepted risks

- A1 The generic `read_document` tool a copy creates is tenant-wide, even for a project agent (no connection, no credential, run-scoped at run time).
- A2 A real model can still be steered by document text into a schema-valid but false result; the controls are the schema, the Validator, `needs_review` and human approval, not filtering.
- A3 Shipped instructions are copied verbatim; the tenant may weaken them in its own draft (it owns the copy; publish is maker-checker).

## 6. Security-sensitive actions for `build-platform-audit`

Record (actor, tenant, project, ids, never content): template used (template id and version, agent id, draft id, tool outcomes); use refused (Planned, unreachable project, permission); tool created by a copy; compensation archive done or failed.

## 7. What I could not verify

- Behaviour against a real model: only the definitions and the copy path were tested; injection resistance of the new wording is unmeasured.
- The Console was read, not run; the Console Vitest suite was not run by me.
- The full AgentCatalog, WebApiGateway and AgentRunner suites were not run by me (filters below only).

## 8. Changes made in this review, and tests run

- Instruction wording only, in `src/AgentCatalog/AgentPlatform.AgentCatalog.Application/Templates/Definitions/`: `document-extractor.template.json` (steps 1 and 2), `validator.template.json` (how-to-work step 3), `classifier-router.template.json` (rule 5), `summarizer-reporter.template.json` (rule 5). No schema, limit or tool changed; `templateVersion` stays 1 (never shipped).
- Test added: `AgentTemplateDefinitionTests.Instructions_TreatInputsAsUntrustedData` (pins the S5 wording).
- Runs (database `AgentPlatformStarters`, `MSBUILDDISABLENODEREUSE=1`): AgentCatalog.Tests filter `AgentTemplate` 36 passed (35 before the change); WebApiGateway.Tests filter `AgentTemplates|AgentCatalogRoutePermission` 84 passed before the change, `AgentTemplates` 7 passed after.

## 9. Sign-off

**Needs revision.** Blocking: S1 (tool reuse crosses the project boundary). S2 and S3 should go into the same revision because they touch the same method. S4, S6 to S9 can follow as hardening. After S1 is fixed with its test, this review signs off as Approved.

## 10. Re-review of S1, S2, S3 (2026-11-19)

- **Reviewed:** commit `19c51886` on `feat/starter-agents` (`C:\wt\starters`): `AgentTemplateService.ResolveToolAsync`, `FreeName`, the single retry and `TryArchiveAsync`; the tests in `AgentTemplateServiceTests.cs`; `templateErrors.ts`. Read alongside `SqlToolCatalogStore.ListAsync`/`InsertToolAsync`, `ToolCatalogWriter.CreateToolAsync`, `AgentCatalogWriter.ArchiveAgentAsync`, `AgentTemplatesController.Use` and `CatalogControllerBase`.

**S1, closed.** `visible` keeps only `ProjectId is null || ProjectId == projectId` before ordering, before `GetToolAsync`, and before anything goes into the result (`AgentTemplateService.cs:284-286`). The filter applies to the summary list, so the tool's status doesn't matter: a Published or Draft tool in another project is never read, pinned or named. Archived tools are excluded because the reuse list uses the default `includeArchived: false` (`SqlToolCatalogStore.cs:76`). A project the caller *can* reach that is not the agent's project is also excluded: the filter compares with the agent's `projectId`, not with membership. For a tenant-wide copy (`projectId == null`) only tenant-wide tools pass. The agent's own project is checked for reach by `CallerProjectAccess.CanAccessAsync` before the service runs (`AgentTemplatesController.cs:73`), and `GetToolAsync` stays tenant-filtered. Test `Use_TenantWideCopy_NeverReusesAToolOfAnotherProject_ButReusesOneOfItsOwnProject` uses the real stores. Without the filter, the published project tool would be pinned, the store would refuse it, and the test would fail. It also proves the same tool is reused for a copy into its own project.

**S2, closed.** `taken` comes from `ListAsync(tenantId, null, includeArchived: true)`, which matches `UQ_Tools_Tenant_Name`. It is compared case-insensitively (the database collation is case-insensitive too), and only the chosen name is ever returned. A unique-key conflict on `CreateToolAsync` (the only conflict `InsertToolAsync` raises, `SqlToolCatalogStore.cs:186-188`) is retried once with the next suffix. On a second conflict, the `AgentCatalogConflictException` passes the inner `catch` (which catches only authorization), reaches the `UseAsync` catch, archives the new agent, and is rethrown as a 409 with the fixed title "A tool with this name already exists." That title names no tool and no id. The Console shows "<server message> No agent was added to your list." (`templateErrors.ts:41`), which is true once the agent is archived. Tests `Use_NameHeldByAnArchivedTool_GetsTheNextSuffix` (real archive through the real writer; it would also fail if archived tools were reused) and `Use_LosingTheToolNameRace_RetriesOnceWithTheNextSuffix` (wraps the real writer, so the real unique index raises the conflict; it fails without the retry) are real.

**S3, closed.** `TryArchiveAsync(agentId, CancellationToken.None)` (`AgentTemplateService.cs:200`). Archiving needs only `agents.manage`, which the caller already holds, so the cleanup cannot be refused for lack of permission. A failed archive is logged, not thrown. The orphaned tenant-level draft tool is documented in the code comment and accepted (A1).

**Hardening, not blocking (can be follow-ups):**
- **R1, test gap.** The archived-name and other-project-name tests would also pass with the retry alone, because one conflict and one retry give `_2` either way. So nothing proves the wider `taken` set on its own. Add this test: create and archive `read_document` and `read_document_2` (two copies, archive both tools), then a third copy must create `read_document_3`. With the retry alone it would hit two conflicts and fail.
- **R2, test gap.** The second-conflict path is untested. Add this test: a wrapping writer whose `CreateToolAsync` always throws `AgentCatalogConflictException`. Assert that `UseAsync` throws `AgentCatalogConflictException`, that the agent row it created has `ArchivedAt IS NOT NULL`, and that no non-archived agent is left in the tenant.
- **R3, test gap.** S1 is pinned only with a Published project tool. Add the Draft variant: a draft `read_document` in another project, then a tenant-wide copy must neither return its `toolId` nor say "Publish the tool 'read_document'" for it. The code path is the same filter, so this is a regression guard only.
- **R4, accepted (A4).** A suffixed name (`read_document_2`) tells the caller that some tool with the template's fixed name exists somewhere in the tenant (archived, or in another project). It is one bit about a name the platform chose, not the caller. No id, project or content is revealed.
- **R5, info.** The `taken` read loads every tool summary in the tenant. Later, replace it with a name-prefix existence query if catalogs grow large.
- **R6, info.** If the cleanup archive itself fails (logged), "No agent was added to your list" is not true. A 400 raised after the agent was created can also leave the orphaned draft tool behind while the Console says "Nothing was created". Both are rare. Revisit the wording if `build-platform-audit` surfaces them.

- **Runs** (database `AgentPlatformStarters`, `MSBUILDDISABLENODEREUSE=1`): `dotnet test tests/AgentPlatform.AgentCatalog.Tests --filter "FullyQualifiedName~AgentTemplate"`: 42 passed, 0 failed, 0 skipped.
- **Not verified:** the Console Vitest suite and the WebApiGateway HTTP tests were not run in this re-review. The Console wording was checked by reading, together with the existing assertion in `Templates.test.tsx:179`.

**Sign-off (Security Engineer, 2026-11-19): Approved.** S1, S2 and S3 are fixed with real-database tests. R1 to R3 are recommended follow-up tests, and R4 to R6 are accepted or informational. No spec-level gap.
