---
name: build-queue-dispatch
description: Queue step 13 (owner, 2026-11-26). Dispatcher and performer pattern so queue work scales across Runners. Adds an "Add to queue" workflow step (one item per row, own project's queue only, capped, idempotent per run, node and iteration, audited), saves the performer run's result fields on the queue item and shows them in Runs > Queues, and adds a read-only "Read queue items" step so a scheduled summary workflow can build a report. Backend first; the Console slice waits for an owner mockup.
---

# Build: Queue dispatch and run results

## Order and depth
- Queue step 13. Owner, 2026-11-26. Dispatcher workflow: Read table (`file.read_table`, step 12) > For Each row > **Add to queue**. Performer workflow: the existing Queue trigger (queue consumer: one run per item, `maxConcurrency`, atomic claims, retries, crash recovery) with the item as run input. Summary workflow: a schedule trigger > **Read queue items** > build a report > Send email (step 14, later, not this chunk).
- Depends on (all merged): `build-queues-service`, `build-queue-operations`, `build-queue-consumer`, `build-tabular-file-reading`, `build-platform-audit`, `build-platform-api-consolidation` (service principals and `/internal/v1`), the For Each node (`loop.foreach`).
- ADR `docs/architecture/decisions/0007-guarded-agentic-orchestration.md`: step 13 is a plain workflow step that guarded zones will use later. Do not build zones, a batch-finished trigger, or the Send email step.
- Parallel work: step 15 (`build-run-failure-status`, worktree `C:\wt\fail`) also touches the Runner (run end and failure status) and may add a migration. Keep the diff focused; do not refactor shared Runner files; touch `QueueOutcomeMapper` only in the success branch. Whoever merges second integrates the first. Take the next free migration number at the time you finish (last on master: `0074`).
- Roles: **Backend Dev (queue dispatch)** (`middleware-api-agent`) builds. **Security Engineer (queue dispatch)** (`security-agent`): design review of this brief before code (threat note `docs/architecture/threat-models/queue-dispatch.md`, controls `QD-C01...`), acceptance review. Architect reviews. At most two revision cycles. Backend only in this dispatch; **the Console slice (Studio editors, Runs > Queues results) waits for the owner's mockup approval and is a later dispatch**.

## What already exists (reuse, do not rebuild)
- **Queues:** `queues.WorkQueues` (TenantId, ProjectId, MaxRetries), `queues.QueueItems` (SpecificContent JSON, Reference with a filtered unique index on (QueueId, Reference), Priority, status, RetryCount, `OutputData`, `ExceptionMessage`, StartedAt, EndedAt), `queues.QueueItemRuns`. `IQueueWriter.AddItemAsync` (needs `queues.manage` for a user), `IQueueConsumer`, `IWorkQueueManagementService` (list items, status filter, paging). Email intake adds items under `svc.queues.add-for-intake` (precedent for a service principal writing items).
- **Consumer outcome:** `QueueOutcomeMapper.Map` (`src/QueueConsumer/.../QueueOutcome.cs`): a Completed run with `Succeeded != false` stores `{"runId","attempt"}` as the item's `OutputData`; the run's own output stays with the run. The run's recorded output is `WorkflowRunOutput` (`FinalNodeId`, `Succeeded`, `OutputSummary`, `OutputPayloadJson` = the last node's output). `TerminalNodeExecutor` carries the previous node's output forward.
- **Run input contract:** `{ item: { id, queueId, reference, attempt }, payload: <content as JSON> }` (`QueueRunInput`, cap `MaxPayloadBytes` 256 KiB, ceiling 1 MiB).
- **Runner to Platform API:** service token minted per request (`ServiceTokenIssuer`, tenant-scoped, client `agent-runner`), routes under `/internal/v1` declared `.Audited(...).RequireCaller(PrincipalKind.Service, <svc permission>)` (precedent: `ApprovalTaskEndpoints`, `HttpApprovalTaskServiceClient`); service permissions are data (`tenancy.ServicePermissions`, `ServiceAccountPermissions`; migrations `0040`, `0049`, `0060` show the shape).
- **Run attribution:** `IRunAttributionReader` / `SqlRunAttributionReader` (a run's project and starter, joined through the workflow, tenant-filtered). **Project and tenant come from the run, never from a binding or the request body.**
- **Bindings:** `NodeBindings.Bindable` (`docs/extending-node-types-and-connectors.md`), `MappingEvaluator` (the `agent.invoke` `InputBindings` JSON mapping), the For Each item fields `{{item.x}}`.
- **Node type steps:** `docs/extending-node-types-and-connectors.md` (executor, DI line, descriptor, fixture regeneration, parity tests, `PromotionGraphValidator`).

## Decisions (with reasons)

### D1. The write goes through the Platform API, not from the Runner into SQL
The Runner never writes `queues.*` tables. It calls a Platform API service route as `agent-runner` with a new service permission. Reason: tenant, project, queue ownership, caps, idempotency and audit then live in one server-side place that a compromised Runner token cannot widen beyond the run's own tenant and project.
- `POST /internal/v1/runs/{runId}/queue-items` body `{ queueId, content, reference?, batchId?, nodeKey }`; permission `svc.queues.add-from-run`. Answers 201 `{ itemId, duplicate:false }`, 200 `{ itemId, duplicate:true }` for a replay, 404 for every unreachable case (run not of the token's tenant, run already ended, queue missing, queue of another project or tenant: one identical answer), 413 content too large, 422 caps and shape errors with a fixed code, 429 backlog cap.
- `POST /internal/v1/runs/{runId}/queue-items/read` body `{ queueId, status?, batchId?, createdFrom?, createdTo?, maxItems, includeContent? }`; permission `svc.queues.read-from-run`; same scoping; read-only.
- **Scoping rule (one helper, reused by both routes):** tenant from the validated service token; the run must exist for that tenant and be active (not Completed, Failed or Cancelled); the run's project comes from the run's workflow; the queue must exist in that tenant with `queue.ProjectId == run's project` (a run with no project, or a queue with none, is refused). Validate with `IProjectReader`. This is not a user-membership question, so `IProjectAccessPolicy` is not used on this path; say so in a comment.
- Migration: grant `svc.queues.add-from-run` and `svc.queues.read-from-run` to `agent-runner` only (new rows in `tenancy.ServicePermissions` and `ServiceAccountPermissions`, as `0049` does). No persona gets them; no user holds a `svc.*` code.

### D2. Item columns and idempotency
Migration adds to `queues.QueueItems`: `BatchId NVARCHAR(100) NULL`, `AddedByRunId UNIQUEIDENTIFIER NULL`, `AddedByNodeKey NVARCHAR(300) NULL`, a **filtered unique index** `(QueueId, AddedByRunId, AddedByNodeKey) WHERE AddedByRunId IS NOT NULL` (insert-first; a violation returns the existing item as `duplicate:true`, never a second row) and an index for batch reads. `Reference` stays the author's optional visible reference (still unique per queue when given). `nodeKey` is `<nodeId>` plus the For Each iteration path (for example `add1#7`; nested loops `add1#3.2`), built by the Runner from `NodeContext`, validated by the server (plain `[A-Za-z0-9_.#-]`, at most 300). Result: an activity retry, a DTF replay, or a re-run of the node never adds a duplicate. Two parallel identical calls produce one row (test it with real parallel calls).

### D3. Caps (config, lower-only; defaults in brackets)
Item content at most 64 KiB serialized and a JSON object (no arrays or scalars at the top level); at most 500 items added per run (counted in the table, not in memory); queue backlog (New + InProgress items) at most 10,000 per queue, else 429 with a plain text; `batchId` at most 100 chars, no control characters; `reference` at most 400 chars. All caps are checked server-side; the executor repeats the cheap ones before the call. Never cut short silently: a cap breach fails the node with a stable code.

### D4. The "Add to queue" node (`queue.add_item`, group Actions)
Activity (`AddToQueueNodeExecutor` in `AgentRunner.Infrastructure/NodeExecutors`, an HTTP client port in `Application/Interfaces`). Properties:

| Property | R | B | Meaning |
|---|---|---|---|
| `QueueId` | yes | no | Pinned: the queue (GUID) of the run's own project. **Not bindable**, so a binding can never redirect items to another queue. |
| `Content` | yes | yes | A JSON mapping evaluated like `InputBindings` (`{"invoice":"{{item.Invoice}}","amount":"{{item.Amount}}"}`) into the item's content object. |
| `Reference` | | yes | Optional text (for example `{{item._row}}` or an invoice number); unique per queue when given; a clash with an item from another run is a plain failure `QUEUE_REFERENCE_EXISTS`. |
| `BatchId` | | yes | Optional text grouping items of one dispatch (for example `{{input.batchId}}` or a date); used by Read queue items. |

Output: `{ itemId, duplicate, queueId, batchId, reference }`. Failures: stable codes with fixed text (`QUEUE_NOT_FOUND`, `QUEUE_CONTENT_INVALID`, `QUEUE_CONTENT_TOO_LARGE`, `QUEUE_RUN_LIMIT`, `QUEUE_BACKLOG_FULL`, `QUEUE_UNAVAILABLE` as the only Transient one). A retry of an outcome the server already recorded is safe by D2. Not added to `SubWorkflowAllowedNodeTypes`. Bindable keys must equal the descriptor's.

### D5. The "Read queue items" node (`queue.read_items`, group Actions)
Properties: `QueueId` (pinned, not bindable), `Status` (enum any, New, InProgress, Successful, Failed, Abandoned; default any), `BatchId` (bindable), `CreatedFrom` and `CreatedTo` (bindable, ISO 8601 UTC), `SinceHours` (number, optional, 1 to 720, an alternative to `CreatedFrom` for scheduled summaries; not both), `MaxItems` (1 to 500, default 100), `IfMoreItems` (`fail` or `takeFirst`, default `fail`), `IncludeContent` (default false). Output: `{ untrusted:true, count, truncated, items:[{ itemId, reference, batchId, status, retryCount, createdAt, startedAt, endedAt, error, result, content? }] }`, at most 256 KiB (else `QUEUE_READ_TOO_LARGE`; never cut short). `error` is the item's already-sanitized failure text, `result` its saved result (D6). A For Each can loop over `items` (`Path = items`). Strictly read-only; never claims or changes an item. The result is data from other runs: untrusted text, like email.

### D6. Run results on the queue item
- A performer workflow declares its result on its **End step** (node type `terminal`): a new optional `Result` property, a JSON mapping like D4's `Content` (for example `{"entryNumber":"{{nodes.erp.output.entryNumber}}","readBack":"{{nodes.verify.output.value}}","issues":"{{nodes.check.output.issues}}"}`), bindable. When set, the terminal node's output is `{ "result": { ... } }` (the resolved object, at most 16 KiB, a JSON object); when not set, unchanged behaviour. Check whether `NodeBindings`/the orchestrator already resolves bindables for `terminal`; if the orchestrator needs a change, **version it** (`OrchestrationVersion`), add a replay test with an instance started before the change, and tell the Architect. Prefer no orchestration change.
- `QueueOutcomeMapper` success branch: read `OutputPayloadJson` of the run output, take `result` if it is a JSON object, cap it (16 KiB), apply the shared run-text redaction filter to string values, and store `OutputData = {"runId","attempt","result"}`. A missing or unreadable result stores `{"runId","attempt"}` as today. A failed item keeps its sanitized `ExceptionMessage` and stores no result (results are for successes).
- Item read API (`GET /api/v1/queues/{queueId}/items`, `QueueItemSummary`) gains `batchId`, `addedByRunId` and `result` (parsed JSON, or null), and a `batchId` filter parameter. No new permission: the route's current permission and project rules apply unchanged.

### D7. Audit (required, `IAuditWriter`)
`queues.item.added-by-run` (Granted, written in the same step as the insert; a failed audit write fails the call and adds nothing, as the other required audits do), `queues.item.add-denied` (Denied, with a fixed reason code, for every refusal), `queues.items.read-by-run` (Granted and Denied). Records carry ids, counts and codes only: never content, reference, batch id, result or any bound value. Declare the routes with `.Audited(...)`.

### D8. Untrusted data (row values reach items, items reach agents)
Row values are data from a file the author did not write. They are stored as JSON values only, never interpreted; the content is size- and shape-capped; the performer receives them as `payload` exactly as email items do. The Security Engineer decides at design review whether the consumer should mark run-added content (for example a `source` value on the run input); if so, add it in `QueueRunInput` in one place, backward compatible, with a test. Authors' rule to document: **keep all browser work for one item inside one agent step (one browser per agent step).**

## Deliverables
1. **T1 data and server.** Migration (columns, indexes, two service permissions), the two internal routes, the shared scoping helper, caps and options, audit, `QueueItemSummary` additions and the `batchId` filter. Domain/Application/Infrastructure/Api layering as everywhere; only `Program.cs` imports Infrastructure.
2. **T2 Runner.** The two executors, descriptors in `NodeTypeDescriptorCatalog` (text, limits and a worked example each; `EditableInStudio` false until the Console slice lands, unless the fixture or parity tests require otherwise: follow `docs/extending-node-types-and-connectors.md`), `NodeBindings`, DI lines, the HTTP client with the service token handler, the `terminal` `Result` property, regenerated Studio fixture (`frontend/console/src/features/studio/nodeTypes.server.json`; run the Console parity test too), the mapper change, `PromotionGraphValidator` rules (queue GUID well-formed; if the validator already resolves trigger targets, also that the queue exists in the workflow's project) and the promotion allow-lists the other nodes use.
3. **T3 tests.** Real code on the real path, fixed tenants and users only (never create tenants or users; inside a fixed tenant create uniquely named projects and queues): the route end to end through the real host and a real `HttpClient` Runner client (not only a fake); idempotency including parallel calls and an activity replay; every scoping refusal returns the identical 404 (other tenant, other project, ended run, run with no project, unknown queue); each cap; a token without the permission and a user token are refused (and audited as 403); audit rows exist and hold no values; the mapper stores `result` and caps it; a Failed item stores no result; the read step filters (status, batch, dates, `SinceHours`), caps and never changes an item; descriptor, bindable-key and Studio parity tests; a dispatcher > performer > summary test over the real consumer if feasible within the existing QueueConsumer test fixtures.
4. **T4 records.** `docs/platform-status.md` (queue step 13 section: routes, tables, permissions, caps, limits, migration number), `docs/implementation-log.md` (dated entry marked not yet merged), `docs/extending-node-types-and-connectors.md` only if the process changed, the threat note, and a short section on the dispatcher/performer/summary pattern with the one-browser-per-agent-step rule in `docs/` (pick the existing queue or workflow guide). Help pages come with the Console slice.

## Do not
- Do not write `queues.*` tables from the Runner, or add a second membership or tenant check: tenant and project come from the token and the run.
- Do not make `QueueId` bindable; do not accept a tenant, project, user or run id from the body.
- Do not build a batch-finished trigger, zones, Send email, a Console screen, or a user route that adds items from the browser.
- Do not log or audit content, references, batch ids or results; no `Console.WriteLine`/`AddConsole()`.
- Do not change existing orchestration behaviour without a version bump and a replay test; do not touch step 15's run-failure logic.
- Do not create databases, tenants or users; OwnerTest only (`$env:AGENTPLATFORM_TEST_DATABASE='AgentPlatformOwnerTest'`), non-default ports, `-nodeReuse:false`, `MSBUILDDISABLENODEREUSE=1`, `dotnet build-server shutdown` at the end. Never ports 5000, 5173-5180, 8443, 8843. Run targeted suites only (QueueConsumer, QueuesService, PlatformApi routes you touch, the AgentRunner classes you touch, WorkflowRegistry if promotion rules changed); the coordinator runs the full AgentRunner suite at merge.

## Definition of Done
- [ ] Both routes exist under `/internal/v1`, service-only, audited, scoped as D1, with identical 404 for every unreachable case.
- [ ] Idempotency per run, node and iteration holds under retry, replay and parallel calls (tests).
- [ ] Caps D3 enforced server-side, each with a test; no silent truncation anywhere.
- [ ] `queue.add_item` and `queue.read_items` executors, descriptors, bindable keys, fixture and parity tests pass; `QueueId` is not bindable.
- [ ] Terminal `Result` and the mapper store a capped, redacted result on a successful item; item read API returns `batchId`, `addedByRunId`, `result`, and filters by `batchId`.
- [ ] Orchestration behaviour unchanged for existing graphs (or versioned with a replay test).
- [ ] Audit rows written, required, value-free.
- [ ] Threat note with controls `QD-C01...` and Security Engineer acceptance.
- [ ] Documentation convention met on every file; layering rules; no Console logging; status docs updated.
- [ ] Targeted suites green on OwnerTest; migration number recorded.
