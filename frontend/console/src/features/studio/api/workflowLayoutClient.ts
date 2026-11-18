// File: workflowLayoutClient.ts
// Client for GET/PUT /api/v1/workflow-studio/layouts/{workflowId} (WorkflowLayoutsController) -
// the saved hand-dragged node positions for a workflow. Goes through Console's `apiFetch` (proxied
// to the Gateway, bearer token attached), like workflowStudioChatClient.ts.
//
// Why a separate endpoint instead of saving positions in the graph: registry workflow versions are
// immutable and content-hashed, so positions inside the versioned graph document would mint a new
// version every time a box moved. Layout is presentation-only and lives in studio.WorkflowLayouts.

import { apiFetch } from '@/shared/api/httpClient';
import { ApiError } from '@/shared/api/errors';
import type { LayoutDirection, NodePosition } from '../components/Canvas/layout';

/** A workflow's saved layout in the shape the canvas uses. */
export interface WorkflowLayout {
  readonly positions: ReadonlyMap<string, NodePosition>;
  readonly direction: LayoutDirection;
}

/** Loads and saves a workflow's layout. */
export interface IWorkflowLayoutClient {
  /** Returns the saved layout, or null when none was ever saved (HTTP 404). */
  load(workflowId: string): Promise<WorkflowLayout | null>;
  /** Replaces the saved layout (an empty `positions` is how Tidy layout clears it). */
  save(workflowId: string, layout: WorkflowLayout): Promise<void>;
}

/** Wire shape of the Gateway's WorkflowLayoutDto (camelCase JSON). */
interface WorkflowLayoutWire {
  positions?: Record<string, { x?: number; y?: number }>;
  direction?: string;
}

/** Serializes the position map to the PUT body's plain object. */
export function positionsToWire(positions: ReadonlyMap<string, NodePosition>): Record<string, { x: number; y: number }> {
  const out: Record<string, { x: number; y: number }> = {};
  for (const [nodeId, p] of positions) out[nodeId] = { x: p.x, y: p.y };
  return out;
}

/** Parses a wire layout, dropping any entry whose x/y is not a finite number (a hand-edited or corrupt row must not poison the canvas with NaN positions). */
export function wireToLayout(wire: WorkflowLayoutWire): WorkflowLayout {
  const positions = new Map<string, NodePosition>();
  for (const [nodeId, p] of Object.entries(wire.positions ?? {})) {
    if (typeof p?.x === 'number' && typeof p?.y === 'number' && Number.isFinite(p.x) && Number.isFinite(p.y)) {
      positions.set(nodeId, { x: p.x, y: p.y });
    }
  }
  return { positions, direction: wire.direction === 'vertical' ? 'vertical' : 'horizontal' };
}

/** The real HTTP implementation. */
export class HttpWorkflowLayoutClient implements IWorkflowLayoutClient {
  /** @inheritdoc A 404 means "never saved" and maps to null; every other failure propagates as ApiError. */
  async load(workflowId: string): Promise<WorkflowLayout | null> {
    try {
      const wire = await apiFetch<WorkflowLayoutWire>(`/api/v1/workflow-studio/layouts/${encodeURIComponent(workflowId)}`);
      return wireToLayout(wire);
    } catch (err) {
      if (err instanceof ApiError && err.kind === 'not-found') return null;
      throw err;
    }
  }

  /** @inheritdoc */
  async save(workflowId: string, layout: WorkflowLayout): Promise<void> {
    await apiFetch<unknown>(`/api/v1/workflow-studio/layouts/${encodeURIComponent(workflowId)}`, {
      method: 'PUT',
      body: { positions: positionsToWire(layout.positions), direction: layout.direction },
    });
  }
}
