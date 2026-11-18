// File: EdgeInspector.tsx
// The edge counterpart to NodePropertyEditor.tsx - lets the author change a selected edge's
// condition type (Always/OnSuccess/OnFailure) or delete it. Kept as its own small component
// (rather than folded into NodePropertyEditor) since an edge's "schema" is fixed and tiny (one
// enum field), unlike a node's registry-driven, variable schema.
// Updated 2026-11-08 (build-console-design-system): Delete edge is the inline danger Button.

import { Button } from '../../../components/ui';
import type { ChangeEvent } from 'react';
import type { EdgeConditionType, GraphEdge } from '../../domain/types';

/** Props for the edge inspector. */
export interface EdgeInspectorProps {
  readonly edge: GraphEdge;
  readonly onConditionChange: (conditionType: EdgeConditionType) => void;
  readonly onDelete: () => void;
}

const CONDITION_OPTIONS: readonly EdgeConditionType[] = ['Always', 'OnSuccess', 'OnFailure'];

/** Renders the selected edge's condition-type selector and a delete action. */
export function EdgeInspector({ edge, onConditionChange, onDelete }: EdgeInspectorProps) {
  return (
    <div className="flex flex-col gap-3 p-3" data-testid="edge-inspector">
      <h2 className="text-sm font-semibold text-ink">
        Edge {edge.fromNodeId} → {edge.toNodeId}
      </h2>

      <div className="flex flex-col gap-1">
        <label htmlFor="edge-condition" className="text-xs text-ink-soft">
          Condition
        </label>
        <select
          id="edge-condition"
          value={edge.conditionType}
          onChange={(e: ChangeEvent<HTMLSelectElement>) => onConditionChange(e.target.value as EdgeConditionType)}
          className="border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink"
        >
          {CONDITION_OPTIONS.map((option) => (
            <option key={option} value={option}>
              {option}
            </option>
          ))}
        </select>
      </div>

      <Button variant="danger-text" onClick={onDelete} className="self-start border border-danger">
        Delete edge
      </Button>
    </div>
  );
}
