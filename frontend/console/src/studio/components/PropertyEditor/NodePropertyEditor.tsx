// File: NodePropertyEditor.tsx
// Renders a real, editable form for one selected node, generated from its INodeTypeDefinition's
// own getPropertySchema() - never a node-type-specific switch statement (the same OCP seam the
// node type registry itself guarantees: a new node type's property form appears automatically the
// moment its own INodeTypeDefinition is registered, with zero changes to this file).

import type { ChangeEvent } from 'react';
import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import type { GraphNode } from '../../domain/types';

/** Props for the property editor. */
export interface NodePropertyEditorProps {
  readonly node: GraphNode;
  readonly definition: INodeTypeDefinition | undefined;
  readonly isStart: boolean;
  readonly onPropertyChange: (key: string, value: string) => void;
  readonly onDisplayNameChange: (value: string) => void;
  readonly onSetAsStart: () => void;
  readonly onDelete: () => void;
}

/**
 * Renders one labeled input per schema field, plus the display-name field and the node-level
 * actions (set as start / delete).
 *
 * Steps:
 * 1. Render the display name as a plain text field - it is not part of any node type's own schema
 *    (every node type shares it), so it is handled once here rather than duplicated per schema.
 * 2. For each schema field, render a `<select>` for "enum" fields (populated from enumValues - for
 *    toolkit.http's ConnectorType this is the real catalog) and a plain `<input>` otherwise,
 *    wired to the node's current properties value, falling back to the schema's own default.
 * 3. Every input carries a real, associated `<label>` (via htmlFor/id) - no icon-only or
 *    unlabeled control, per this chunk's accessibility bar.
 */
export function NodePropertyEditor({ node, definition, isStart, onPropertyChange, onDisplayNameChange, onSetAsStart, onDelete }: NodePropertyEditorProps) {
  const schema = definition?.getPropertySchema() ?? {};

  return (
    <div className="flex flex-col gap-3 p-3" data-testid="node-property-editor">
      <h2 className="text-sm font-semibold text-ink">{definition?.displayName ?? node.nodeType} — {node.nodeId}</h2>

      <div className="flex flex-col gap-1">
        <label htmlFor="displayName" className="text-xs text-ink-soft">Display name</label>
        <input
          id="displayName"
          type="text"
          value={node.displayName ?? ''}
          onChange={(e: ChangeEvent<HTMLInputElement>) => onDisplayNameChange(e.target.value)}
          className="border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink"
        />
      </div>

      {Object.entries(schema).map(([key, field]) => {
        const inputId = `prop-${node.nodeId}-${key}`;
        const currentValue = node.properties[key] ?? field.default ?? '';
        return (
          <div key={key} className="flex flex-col gap-1">
            <label htmlFor={inputId} className="text-xs text-ink-soft">
              {field.title}
              {field.required && <span className="text-danger"> *</span>}
            </label>
            {field.type === 'enum' ? (
              <select
                id={inputId}
                value={currentValue}
                onChange={(e: ChangeEvent<HTMLSelectElement>) => onPropertyChange(key, e.target.value)}
                className="border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink"
              >
                <option value="">— choose —</option>
                {(field.enumValues ?? []).map((value) => (
                  <option key={value} value={value}>
                    {value}
                  </option>
                ))}
              </select>
            ) : (
              <input
                id={inputId}
                type={field.type === 'number' ? 'number' : 'text'}
                value={currentValue}
                onChange={(e: ChangeEvent<HTMLInputElement>) => onPropertyChange(key, e.target.value)}
                className="border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink"
              />
            )}
            {field.description && <p className="text-xs text-ink-muted">{field.description}</p>}
          </div>
        );
      })}

      <div className="flex gap-2 pt-2 border-t border-line">
        <button
          type="button"
          onClick={onSetAsStart}
          disabled={isStart}
          className="text-sm px-2 py-1 rounded-sm border border-border bg-surface text-ink disabled:opacity-50"
        >
          {isStart ? 'Start node' : 'Set as start'}
        </button>
        <button type="button" onClick={onDelete} className="text-sm px-2 py-1 rounded-sm border border-danger text-danger bg-surface">
          Delete node
        </button>
      </div>
    </div>
  );
}
