-- File: 0032_Queues_AbandonedStatusDescription.sql
-- build-queue-operations (Tier 8), owner decision 2026-11-07, component-technical-specification.md
-- section 16. The stale-claim sweep now PERSISTS Abandoned (StatusId 5) for an item whose claim went
-- stale, instead of treating it as a momentary marker on the way back to New/Failed. An Abandoned item
-- is not retried automatically; it waits for a manual re-queue (same as Failed). Only the description
-- text of the ref row changes: no schema change, and no new index - the status filter and count on the
-- items listing seek IX_QueueItems_Claimable (QueueId, StatusId, ...) on its leading two columns.
-- Idempotent: an UPDATE by key.

UPDATE ref.QueueItemStatusCodes
SET Description = 'Claim went stale (crashed worker) and the stale-claim sweep gave up on it; not retried automatically, waits for a manual re-queue'
WHERE StatusId = 5;
GO
