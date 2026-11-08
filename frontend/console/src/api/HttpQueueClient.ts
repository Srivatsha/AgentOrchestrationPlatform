/**
 * File: HttpQueueClient.ts
 * The real `IQueueClient` implementation, against the real Gateway routes in `QueuesController.cs`.
 * Updated 2026-11-08 (build-queue-operations): paged `listItems` envelope with status filter, `requeueItem`.
 */
import { apiFetch } from './httpClient';
import type { IQueueClient, QueueItemStatus, QueueItemsPage, WorkQueueSummary } from './IQueueClient';

/** HTTP-backed `IQueueClient`. */
export class HttpQueueClient implements IQueueClient {
  /** @inheritdoc */
  listQueues(projectId?: string | null): Promise<WorkQueueSummary[]> {
    const suffix = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return apiFetch<WorkQueueSummary[]>(`/api/v1/queues${suffix}`);
  }

  /** @inheritdoc */
  createQueue(name: string, maxRetries: number, projectId: string | null): Promise<{ queueId: string }> {
    return apiFetch('/api/v1/queues', { method: 'POST', body: { name, maxRetries, projectId } });
  }

  /** @inheritdoc */
  listItems(queueId: string, page: number, pageSize: number, status?: QueueItemStatus | null): Promise<QueueItemsPage> {
    const filter = status ? `&status=${encodeURIComponent(status)}` : '';
    return apiFetch<QueueItemsPage>(
      `/api/v1/queues/${encodeURIComponent(queueId)}/items?page=${page}&pageSize=${pageSize}${filter}`,
    );
  }

  /** @inheritdoc */
  requeueItem(queueId: string, itemId: string): Promise<void> {
    return apiFetch<void>(
      `/api/v1/queues/${encodeURIComponent(queueId)}/items/${encodeURIComponent(itemId)}/requeue`,
      { method: 'POST' },
    );
  }

  /** @inheritdoc */
  addItem(queueId: string, specificContentJson: string, reference: string | null, priority: number): Promise<{ itemId: string }> {
    return apiFetch(`/api/v1/queues/${encodeURIComponent(queueId)}/items`, {
      method: 'POST',
      body: { specificContentJson, reference, priority, dueDate: null },
    });
  }
}
