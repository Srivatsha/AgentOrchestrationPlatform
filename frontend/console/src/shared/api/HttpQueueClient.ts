/**
 * File: HttpQueueClient.ts
 * The real `IQueueClient` implementation, against the real Gateway routes in `QueuesController.cs`.
 * Updated 2026-11-08 (build-queue-operations): paged `listItems` envelope with status filter, `requeueItem`.
 * Updated 2026-11-28 (build-queue-dispatch): batch and category filters, `getItem` (item and attempts) and `exportItems` (CSV through the authenticated client).
 */
import { getToken } from '@/features/auth/tokenStore';
import { ApiError } from './errors';
import { apiFetch } from './httpClient';
import type { IQueueClient, QueueExportResult, QueueItemDetail, QueueItemFilter, QueueItemStatus, QueueItemsPage, WorkQueueSummary } from './IQueueClient';

/**
 * Builds the shared filter part of the items and export queries, each filter only when set.
 * @param status The status filter, or null.
 * @param filter The batch and category filters.
 * @returns A string of `&name=value` pairs (empty when nothing is filtered).
 */
function filterQuery(status: QueueItemStatus | null | undefined, filter?: QueueItemFilter): string {
  let q = '';
  if (status) q += `&status=${encodeURIComponent(status)}`;
  if (filter?.batchId) q += `&batchId=${encodeURIComponent(filter.batchId)}`;
  if (filter?.category) q += `&category=${encodeURIComponent(filter.category.toLowerCase())}`;
  return q;
}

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
  listItems(queueId: string, page: number, pageSize: number, status?: QueueItemStatus | null, filter?: QueueItemFilter): Promise<QueueItemsPage> {
    return apiFetch<QueueItemsPage>(
      `/api/v1/queues/${encodeURIComponent(queueId)}/items?page=${page}&pageSize=${pageSize}${filterQuery(status, filter)}`,
    );
  }

  /** @inheritdoc */
  getItem(queueId: string, itemId: string): Promise<QueueItemDetail> {
    return apiFetch<QueueItemDetail>(`/api/v1/queues/${encodeURIComponent(queueId)}/items/${encodeURIComponent(itemId)}`);
  }

  /**
   * @inheritdoc
   * @remarks
   * Steps:
   * 1. GET the export route with the bearer token (not through `apiFetch`, which parses JSON).
   * 2. A network failure becomes a `network` ApiError; a non-2xx response becomes the classified ApiError.
   * 3. Return the body as a Blob and the truncation flag from `X-Export-Truncated`.
   */
  async exportItems(queueId: string, status?: QueueItemStatus | null, filter?: QueueItemFilter): Promise<QueueExportResult> {
    const headers: Record<string, string> = { Accept: 'text/csv' };
    const token = getToken();
    if (token) headers.Authorization = `Bearer ${token}`;
    const query = filterQuery(status, filter).replace(/^&/, '?');
    let response: Response;
    try {
      response = await fetch(`/api/v1/queues/${encodeURIComponent(queueId)}/items/export${query}`, { headers });
    } catch {
      throw new ApiError('Could not reach the server. Check your connection and try again.', null, 'network');
    }
    if (!response.ok) throw await ApiError.fromResponse(response);
    return { blob: await response.blob(), truncated: response.headers.get('X-Export-Truncated') === 'true' };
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
