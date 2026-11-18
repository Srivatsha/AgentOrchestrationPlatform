/**
 * File: HttpNodeTypeReferenceClient.ts
 * Added 2026-11-14 (build-connector-operations-catalog). The real `INodeTypeReferenceClient`, over the Gateway's
 * `GET /api/v1/node-types` through the shared `apiFetch`.
 */
import { apiFetch } from './httpClient';
import type { INodeTypeReferenceClient, NodeTypeDescriptor } from './INodeTypeReferenceClient';

/** HTTP-backed `INodeTypeReferenceClient`. */
export class HttpNodeTypeReferenceClient implements INodeTypeReferenceClient {
  /**
   * Lists the node type descriptors.
   * @returns The descriptors in palette order (the endpoint returns a bare array).
   */
  listNodeTypes(): Promise<NodeTypeDescriptor[]> {
    return apiFetch<NodeTypeDescriptor[]>('/api/v1/node-types');
  }
}
