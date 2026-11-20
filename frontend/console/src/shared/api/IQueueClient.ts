/**
 * File: IQueueClient.ts
 * Added 2026-10-29 (Tier 5). Contract for the Queues module, against the real Gateway routes
 * backed by build-queues-service (Tier 4).
 * Updated 2026-11-08 (build-queue-operations): paged items envelope, status filter, requeue, abandonedCount.
 */

/** One queue, matching `WorkQueueSummary` on the Gateway. */
export interface WorkQueueSummary {
  queueId: string;
  name: string;
  projectId: string | null;
  maxRetries: number;
  createdAt: string;
  newCount: number;
  inProgressCount: number;
  successfulCount: number;
  failedCount: number;
  /** Items a worker crash left stale (spec section 16); distinct from a real failure. */
  abandonedCount: number;
}

/** One queue item, matching `QueueItemSummary` on the Gateway. */
export interface QueueItemSummary {
  itemId: string;
  queueId: string;
  statusName: 'New' | 'InProgress' | 'Successful' | 'Failed' | 'Abandoned';
  priority: number;
  reference: string | null;
  retryCount: number;
  createdAt: string;
  startedAt: string | null;
  endedAt: string | null;
  exceptionMessage: string | null;
  /** The run of the item's most recent attempt (build-queue-consumer), or null when no run was started. Optional for older servers. */
  lastRunId?: string | null;
  /** How many runs have been started for the item in total. */
  runAttempts?: number;
}

/** One page of a queue's items, matching the Gateway's paged envelope. `totalCount` honors the status filter. */
export interface QueueItemsPage {
  items: QueueItemSummary[];
  totalCount: number;
  page: number;
  pageSize: number;
}

/** The statuses a queue item can be filtered by. */
export type QueueItemStatus = QueueItemSummary['statusName'];

/** Contract for the Queues module. */
export interface IQueueClient {
  /** Lists queues in the ambient tenant, each with live per-status item counts. Added
   * 2026-10-30 (flat project scoping): with `projectId` given, narrowed to that project's own
   * queues; with it omitted/null, unfiltered. */
  listQueues(projectId?: string | null): Promise<WorkQueueSummary[]>;

  /** Creates a queue. Server-side requires the queue-management permission. */
  createQueue(name: string, maxRetries: number, projectId: string | null): Promise<{ queueId: string }>;

  /** Lists one page of a queue's items, newest first. `page` is zero-based; `status` optionally filters. */
  listItems(queueId: string, page: number, pageSize: number, status?: QueueItemStatus | null): Promise<QueueItemsPage>;

  /** Re-queues a Failed or Abandoned item (needs the queue-management permission). Rejects 403/404/409 as `ApiError`. */
  requeueItem(queueId: string, itemId: string): Promise<void>;

  /** Adds an item to a queue. Idempotent when `reference` is supplied. */
  addItem(queueId: string, specificContentJson: string, reference: string | null, priority: number): Promise<{ itemId: string }>;
}
