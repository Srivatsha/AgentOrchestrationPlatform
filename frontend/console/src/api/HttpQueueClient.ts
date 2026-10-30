/**
 * File: HttpQueueClient.ts
 * The real `IQueueClient` implementation, against the real Gateway routes in `QueuesController.cs`.
 */
import { apiFetch } from './httpClient';
import type { IQueueClient, QueueItemSummary, WorkQueueSummary } from './IQueueClient';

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
  listItems(queueId: string, page: number, pageSize: number): Promise<QueueItemSummary[]> {
    return apiFetch<QueueItemSummary[]>(
      `/api/v1/queues/${encodeURIComponent(queueId)}/items?page=${page}&pageSize=${pageSize}`,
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
