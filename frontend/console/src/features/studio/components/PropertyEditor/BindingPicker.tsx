// File: BindingPicker.tsx
// The "Insert binding" menu next to a bindable property. It lists ONLY things the Agent Runner can
// actually resolve for the selected node:
//   * Workflow input            {{input.<path>}}
//   * Earlier steps             outputs of nodes that can reach this node (bindingScope.ts), by the
//                               exact field names the runner emits - never a node that cannot have run
//   * Loop item                 item / index / count, only when the node is inside a for-each body
//   * Assets                    the project's and tenant's NON-credential assets; a Credential asset is
//                               never offered here (it can only be chosen as a credential scope)
// Typing a binding by hand remains possible - the picker only inserts text.
// Updated 2026-11-08 (build-console-design-system review): insert and apply buttons use the shared small button.

import { useState } from 'react';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { AgentContracts } from '../../domain/dataMapping/agentContracts';
import { computeAvailableBindings } from '../../domain/dataMapping/bindingScope';
import { assetBinding, inputBinding, isBindableAssetName, nodeOutputBinding } from '../../domain/dataMapping/bindingSyntax';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { WorkflowGraph } from '../../domain/types';

/** Props for the picker. */
export interface BindingPickerProps {
  readonly graph: WorkflowGraph;
  readonly registry: NodeTypeRegistry;
  /** The node whose property is being edited. */
  readonly nodeId: string;
  /** Assets visible to this workflow (project + tenant); undefined while unknown. */
  readonly assets?: readonly AssetSummary[];
  /**
   * The pinned agent versions' schemas. When an upstream agent step's (or Map Data node's) output schema is known, its typed
   * paths (`status`, `result.total`, `artifacts[0].ref` ...) are offered instead of the flat field list.
   */
  readonly contracts?: AgentContracts;
  /** The id of the property input this picker belongs to, so assistive tech can associate them. */
  readonly describedBy: string;
  /** 'file' offers the file quick picks at the top of the menu (a file property such as Read table's File). */
  readonly quickPicks?: 'file';
  /** Called with the text of the chosen binding, e.g. {{nodes.fetch.output.body}}. */
  readonly onInsert: (bindingText: string) => void;
  /** The button's wording; defaults to "Insert binding" (the Calculate editor says "Insert value from a step"). */
  readonly buttonLabel?: string;
}

const itemClass = 'text-left text-xs px-2 py-1 rounded-sm text-ink hover:bg-surface-2 w-full';

/** The insert-binding menu. */
export function BindingPicker({ graph, registry, nodeId, assets, contracts, describedBy, quickPicks, onInsert, buttonLabel = 'Insert binding' }: BindingPickerProps) {
  const [open, setOpen] = useState(false);
  const [inputPath, setInputPath] = useState('');
  const [itemPath, setItemPath] = useState('');

  const available = computeAvailableBindings(graph, nodeId, registry, contracts);
  const valueAssets = (assets ?? []).filter((a) => a.assetTypeName !== 'Credential' && isBindableAssetName(a.name));

  /** Inserts the chosen binding and closes the picker. */
  const choose = (text: string) => {
    onInsert(text);
    setOpen(false);
  };

  return (
    <div className="flex flex-col gap-1">
      <button
        type="button"
        aria-haspopup="menu"
        aria-expanded={open}
        aria-describedby={describedBy}
        onClick={() => setOpen((o) => !o)}
        className="btn-secondary btn-sm self-start"
      >
        {buttonLabel}
      </button>

      {open && (
        <div role="menu" data-testid="binding-picker-menu" className="flex flex-col gap-2 p-2 border border-border rounded-sm bg-surface max-h-64 overflow-y-auto">
          {quickPicks === 'file' && (
            <section aria-label="Quick picks" className="flex flex-col gap-1" data-testid="binding-quick-picks">
              <h4 className="text-[10px] uppercase tracking-wide text-ink-muted font-semibold">Quick picks</h4>
              <button type="button" role="menuitem" className={itemClass} onClick={() => choose('{{input.attachments[0].artifactId}}')}>
                First email attachment
              </button>
              {available.inLoop && (
                <button type="button" role="menuitem" className={itemClass} onClick={() => choose('{{item.artifactId}}')}>
                  Current item&apos;s file
                </button>
              )}
            </section>
          )}

          <section aria-label="Workflow input" className="flex flex-col gap-1">
            <h4 className="text-[10px] uppercase tracking-wide text-ink-muted font-semibold">Workflow input</h4>
            <button type="button" role="menuitem" className={itemClass} onClick={() => choose(inputBinding())}>
              Whole input
            </button>
            <div className="flex gap-1">
              <input
                type="text"
                aria-label="Input field path"
                placeholder="field path, e.g. amount"
                value={inputPath}
                onChange={(e) => setInputPath(e.target.value)}
                className="flex-1 border border-border rounded-sm px-1 py-0.5 text-xs bg-surface text-ink"
              />
              <button type="button" role="menuitem" disabled={inputPath.trim() === ''} className="btn-secondary btn-sm" onClick={() => choose(inputBinding(inputPath.trim()))}>
                Insert
              </button>
            </div>
          </section>

          <section aria-label="Earlier steps" className="flex flex-col gap-1">
            <h4 className="text-[10px] uppercase tracking-wide text-ink-muted font-semibold">Earlier steps</h4>
            {available.nodes.length === 0 && <p className="text-xs text-ink-muted">No earlier step leads to this node, so there is no output to use yet.</p>}
            {available.nodes.map((source) => (
              <div key={source.nodeId} className="flex flex-col" data-testid={`binding-source-${source.nodeId}`}>
                <span className="text-xs text-ink-soft px-2">{source.label}</span>
                <button type="button" role="menuitem" className={itemClass} onClick={() => choose(nodeOutputBinding(source.nodeId))}>
                  Whole output
                </button>
                {source.paths
                  ? source.paths.map((p) => (
                      <button key={p.path} type="button" role="menuitem" className={itemClass} data-testid={`binding-path-${source.nodeId}-${p.path}`} onClick={() => choose(nodeOutputBinding(source.nodeId, p.path))}>
                        <span className="font-mono">{p.path}</span> <span className="text-ink-muted">({p.type ?? 'any'}{p.required ? ', required' : ''})</span>
                      </button>
                    ))
                  : source.fields.map((field) => (
                      <button key={field.key} type="button" role="menuitem" className={itemClass} onClick={() => choose(nodeOutputBinding(source.nodeId, field.key))}>
                        {field.key} <span className="text-ink-muted">({field.type})</span>
                      </button>
                    ))}
              </div>
            ))}
          </section>

          {available.inLoop && (
            <section aria-label="Loop item" className="flex flex-col gap-1">
              <h4 className="text-[10px] uppercase tracking-wide text-ink-muted font-semibold">Current loop item</h4>
              <button type="button" role="menuitem" className={itemClass} onClick={() => choose('{{item}}')}>item</button>
              <button type="button" role="menuitem" className={itemClass} onClick={() => choose('{{index}}')}>index</button>
              <button type="button" role="menuitem" className={itemClass} onClick={() => choose('{{count}}')}>count</button>
              {available.itemFields.map((field) => (
                <button key={field} type="button" role="menuitem" className={itemClass} data-testid={`binding-item-field-${field}`} onClick={() => choose(`{{item.${field}}}`)}>
                  <span className="font-mono">item.{field}</span> <span className="text-ink-muted">(column of the table)</span>
                </button>
              ))}
              <div className="flex gap-1">
                <input
                  type="text"
                  aria-label="Item field path"
                  placeholder="item field, e.g. sku"
                  value={itemPath}
                  onChange={(e) => setItemPath(e.target.value)}
                  className="flex-1 border border-border rounded-sm px-1 py-0.5 text-xs bg-surface text-ink"
                />
                <button type="button" role="menuitem" disabled={itemPath.trim() === ''} className="btn-secondary btn-sm" onClick={() => choose(`{{item.${itemPath.trim().replace(/^\./, '')}}}`)}>
                  Insert
                </button>
              </div>
            </section>
          )}

          <section aria-label="Assets" className="flex flex-col gap-1">
            <h4 className="text-[10px] uppercase tracking-wide text-ink-muted font-semibold">Assets</h4>
            {valueAssets.length === 0 && <p className="text-xs text-ink-muted">No value assets in this project or tenant.</p>}
            {valueAssets.map((asset) => (
              <button key={`${asset.projectId ?? 'tenant'}-${asset.name}`} type="button" role="menuitem" className={itemClass} onClick={() => choose(assetBinding(asset.name))}>
                {asset.name} <span className="text-ink-muted">({asset.assetTypeName}{asset.projectId ? ', project' : ', tenant'})</span>
              </button>
            ))}
            <p className="text-[10px] text-ink-muted">Credential assets are never inserted into values; choose them in a Credential scope field.</p>
          </section>
        </div>
      )}
    </div>
  );
}
