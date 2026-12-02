<!-- File: g2-queue-item-attachments-proposal.md. Design proposal for Swyft Demo gap G2 (a performer run cannot read the dispatcher run's PDF). Read-only study, 2026-12-02; awaits the owner's decision. Not scheduled. -->
# G2 proposal: performer runs read files the adding run attached to a queue item

Status: accepted by the owner 2026-12-02; scheduled as queue step 17.5, before the AP demo. This is a read-only study of master. It needs the owner's go-ahead before it becomes a chunk (`build-queue-item-attachments`, about 4 builder-days).

## 1. Today
- **One read rule:** `RunArtifactScope.ResolveAsync` (`src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/AgentInvoke/RunArtifactScope.cs`), used by both `ReadDocumentRuntime` (documents and PDF) and `ReadTableNodeExecutor` (`file.read_table`).
- **What it checks:**
  - the artifact is Committed and unexpired;
  - it's in the run's project;
  - either it's the run's own file, or it's an intake (email) file that `IIntakeArtifactReadPolicy` allows;
  - zip, png and jpeg are never readable.

  Every refusal gives the same not-found answer.
- **Precedent:** email-born queue items. `QueueEmailArtifactGrantHook`, an `IQueueItemRunStartHook` that runs before dispatch, finds the message on the server and checks `svc.intake.grant-artifacts`. It writes the audit row first, then an `intake.MessageArtifactGrants (MessageId, RunId, TenantId)` row (migrations 0059 and 0060, with UPDATE and DELETE denied).

## 2. Proposed design
- **Naming the files.**
  - `queue.add_item` gets an optional bindable `Attachments` property: a JSON list of up to 5 artifact ids, for example `["{{extract.artifactId}}"]`.
  - The Platform API checks every id on the server: same tenant and project as the adding run, Committed, unexpired, and readable by the adding run. Otherwise the add is refused with `ATTACHMENT_INVALID`, a validation error that isn't retried.
  - The item content is untouched, so a payload can't forge attachments.
- **Declaration:** a new table `queues.QueueItemArtifacts (TenantId, ProjectId, ItemId, ArtifactId, AddedByRunId, CreatedAt)`, written in the same transaction as the item.
- **Per-run grant:** a new table `queues.QueueItemArtifactGrants (TenantId, ItemId, ArtifactId, RunId)`, with the same DENYs as the email grants. It's written by a second pre-dispatch hook, `QueueItemArtifactGrantHook`:
  - it checks `svc.queues.grant-artifacts`, which only `queue-consumer` gets;
  - it writes the audit row first;
  - a refused grant fails the item with `ATTACHMENT_GRANT_REFUSED`, and an audit failure releases the claim without spending a retry.
- **Check:** one new branch in `RunArtifactScope`. For an artifact that isn't an intake file and isn't the run's own, `IQueueArtifactReadPolicy` allows it only if a grant row exists for this run and artifact and the tenant and project of the run, workflow and artifact all match. Refusals stay the identical not-found.
- **Re-queue and retries:**
  - each run started for the item gets its own grant;
  - a re-queued item keeps its declaration, so the retry run is granted again;
  - a manual rerun, a sub-workflow or another item's run gets nothing.
- **Expiry and purge:** the grant adds no lifetime of its own; the artifact's own expiry decides. Rows cascade when the item or the artifact is purged, and `tests/Shared/LockedTenantPurge.cs` lists both tables.
- **Audit:** `queues.item.attachments.declared` and `queues.artifact-grant.created`, with ids only.
- **Migration:** one, at the next free number (create the tables, add the service permission and its grant, add the restriction DENYs). It's idempotent, in the style of 0059 and 0060.

## 3. Orchestration
- **No versioned change.** The orchestrator only resolves the new binding, like `Content`, with no clock and no GUID.
- **Validation and grants stay out of the orchestrator:** the add is validated in the existing Platform API call, and the grant is written by the consumer.
- **New property:** `NodeBindings`, `NodeTypeDescriptorCatalog` and `PromotionGraphValidator` gain `Attachments` (JSON list, max 5, bindable).
- **Replay:** a replay test confirms old histories replay unchanged.

## 4. Alternatives rejected
- **Copy the file into the performer run on claim.**
  - For: no change to the read rule.
  - Against: it duplicates bytes, and needs a new write path plus its own ownership and purge design.
- **Reuse MessageArtifactGrants with a pseudo email message.**
  - For: no new read path.
  - Against: it distorts the intake model and its audit, and intake ownership is security-sensitive.

## 5. Tests and size
- **Read-rule branches:** granted, ungranted, other project, other tenant, expired, and blocked file types.
- **`Attachments` validation.**
- **SQL-backed round trip:** add, then a performer run reads the file.
- **Grant rules:** a retry run is granted again, while another run for the same item gets nothing.
- **Failure paths:** grant refused, audit failure.
- **Housekeeping:** purge and DENY checks, and replay with an old history.
- **Demo lab end to end:** invoice email, Dispatcher, then Performer reads the PDF.

Size: about 4 builder-days. Migration and stores 1, add path 1, hook and read rule 1, tests and docs 1.

## Owner decision needed
Accept this design, and say where it goes in the queue. A natural slot is before step 18, since the AP demo story depends on the Performer reading the invoice PDF.
