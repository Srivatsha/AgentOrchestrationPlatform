/**
 * File: IQueueClient.ts
 * Added 2026-10-29 (Tier 5). Contract for the Queues module, against the real Gateway routes
 * backed by build-queues-service (Tier 4).
 * Updated 2026-11-08 (build-queue-operations): paged items envelope, status filter, requeue, abandonedCount.
 * Updated 2026-11-28 (build-queue-dispatch): work queue item data (input metadata, attempts, output, failure category), batch and category filters, item detail and CSV export.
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
  /** The batch id the dispatch that added the item set, or null. */
  batchId?: string | null;
  /** The run whose Add to work queue step created the item, or null. */
  addedByRunId?: string | null;
  /** The result the performer's End step saved (a set of named fields), or null. Also at `output.result`. */
  result?: Record<string, unknown> | null;
  /** Who added the item: the run (when a step did) and the source. */
  addedBy?: { runId: string | null; source: QueueItemSource | null } | null;
  /** InputMetadata as stored (written once at add), or null for an item from before the feature. */
  inputMetadata?: QueueInputMetadata | null;
  /** AttemptsData.summary, or null before the first claim. */
  attemptsSummary?: QueueAttemptsSummary | null;
  /** The last ended attempt's failure category, or null. */
  category?: QueueFailureCategory | null;
  /** The last ended attempt's reason code, or null. */
  reasonCode?: string | null;
  /** The last ended attempt's plain message, or null. */
  errorMessage?: string | null;
  /** OutputData as stored, or null. */
  output?: QueueItemOutput | null;
}

/** Where a work queue item came from. */
export type QueueItemSource = 'workflow' | 'console' | 'email';

/** The two failure categories: Business (the workflow stopped the item on purpose) and System (anything else). */
export type QueueFailureCategory = 'Business' | 'System';

/** InputMetadata: static facts written once when the item was added. */
export interface QueueInputMetadata {
  v?: number;
  source?: QueueItemSource;
  runId?: string;
  workflowVersionId?: string;
  step?: string;
  batch?: string;
  row?: number;
  addedAt?: string;
  fields?: Record<string, unknown>;
}

/** AttemptsData.summary. */
export interface QueueAttemptsSummary {
  attempts?: number;
  waitSeconds?: number;
  handlingSeconds?: number;
  neededPerson?: boolean;
  category?: QueueFailureCategory | null;
  reasonCode?: string | null;
}

/** OutputData: what the performer's End step recorded. */
export interface QueueItemOutput {
  v?: number;
  outcome?: 'Successful' | 'Failed' | 'Cancelled';
  result?: Record<string, unknown> | null;
  resultError?: 'RESULT_TOO_LARGE' | 'RESULT_INVALID' | null;
  fields?: Record<string, unknown> | null;
  fieldsError?: 'FIELDS_INVALID' | 'FIELDS_TOO_LARGE' | null;
}

/** One try at an item (one entry of AttemptsData.attempts). */
export interface QueueAttempt {
  n: number;
  runId?: string | null;
  workflowVersionId?: string | null;
  claimedAt?: string | null;
  endedAt?: string | null;
  outcome?: 'Successful' | 'Failed' | 'Cancelled' | null;
  category?: QueueFailureCategory | null;
  reasonCode?: string | null;
  errorMessage?: string | null;
  lastStep?: string | null;
  approvals?: { count?: number; waitSeconds?: number } | null;
}

/** AttemptsData as the item detail returns it. */
export interface QueueAttemptsData {
  attempts?: QueueAttempt[];
  summary?: QueueAttemptsSummary | null;
}

/** The item detail: `{ item, attempts, content }`. */
export interface QueueItemDetail {
  item: QueueItemSummary;
  attempts: QueueAttemptsData | null;
  /** The stored item content as parsed JSON (an object, or any JSON value), or null when the item has none. Workflow, file or email data: show it as plain text only. */
  content?: unknown;
}

/** The extra list filters (the status filter is its own argument). */
export interface QueueItemFilter {
  batchId?: string | null;
  category?: QueueFailureCategory | null;
}

/** A CSV export: the file, and whether the server cut it at its row cap (header X-Export-Truncated). */
export interface QueueExportResult {
  blob: Blob;
  truncated: boolean;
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
  listItems(queueId: string, page: number, pageSize: number, status?: QueueItemStatus | null, filter?: QueueItemFilter): Promise<QueueItemsPage>;

  /** Reads one item with its full attempts history. 404 (an `ApiError`) when the item or queue is missing or unreachable. */
  getItem(queueId: string, itemId: string): Promise<QueueItemDetail>;

  /** Downloads the items as CSV through the authenticated client, with the same filters as the list. Rejects with an `ApiError` on failure. */
  exportItems(queueId: string, status?: QueueItemStatus | null, filter?: QueueItemFilter): Promise<QueueExportResult>;

  /** Re-queues a Failed or Abandoned item (needs the queue-management permission). Rejects 403/404/409 as `ApiError`. */
  requeueItem(queueId: string, itemId: string): Promise<void>;

  /** Adds an item to a queue. Idempotent when `reference` is supplied. */
  addItem(queueId: string, specificContentJson: string, reference: string | null, priority: number): Promise<{ itemId: string }>;
}
