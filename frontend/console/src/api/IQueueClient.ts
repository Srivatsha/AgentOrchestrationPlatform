/**
 * File: IQueueClient.ts
 * Added 2026-10-29 (Tier 5). Contract for the Queues module, against the real Gateway routes
 * backed by build-queues-service (Tier 4).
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
}

/** Contract for the Queues module. */
export interface IQueueClient {
  /** Lists queues in the ambient tenant, each with live per-status item counts. Added
   * 2026-10-30 (flat project scoping): with `projectId` given, narrowed to that project's own
   * queues; with it omitted/null, unfiltered. */
  listQueues(projectId?: string | null): Promise<WorkQueueSummary[]>;

  /** Creates a queue. Server-side requires `queues.manage`. */
  createQueue(name: string, maxRetries: number, projectId: string | null): Promise<{ queueId: string }>;

  /** Lists one queue's items, newest first. */
  listItems(queueId: string, page: number, pageSize: number): Promise<QueueItemSummary[]>;

  /** Adds an item to a queue. Idempotent when `reference` is supplied. */
  addItem(queueId: string, specificContentJson: string, reference: string | null, priority: number): Promise<{ itemId: string }>;
}
