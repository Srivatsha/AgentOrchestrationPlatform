-- File: 0032_Queues_AbandonedStatusDescription.sql
-- build-queue-operations (Tier 8), owner decisions 2026-11-07 and 2026-11-08 ("option B"),
-- component-technical-specification.md section 16. The stale-claim sweep retries a stale claim while
-- the item has retries left, and once they run out PERSISTS Abandoned (StatusId 5) instead of Failed,
-- so a crashed worker is distinguishable from a genuine failure. An Abandoned item waits for a manual
-- re-queue (same as Failed). Only the description
-- text of the ref row changes: no schema change, and no new index - the status filter and count on the
-- items listing seek IX_QueueItems_Claimable (QueueId, StatusId, ...) on its leading two columns.
-- Idempotent: an UPDATE by key.

UPDATE ref.QueueItemStatusCodes
SET Description = 'Claim went stale (crashed worker) on its last retry; waits for a manual re-queue'
WHERE StatusId = 5;
GO
