// File: RouterLinesEditor.tsx
// The "Lines" and "Fallback line" parts of a Router's settings (queue step 17.1a, build-router-step). A Router draws one line for each connection that leaves it: the author
// gives each line a short name and a description of what belongs on it (the agent reads the descriptions and answers with one name), and chooses the fallback line (taken when
// the agent cannot decide). The rows come from the connections drawn on the canvas, so drawing a new connection adds a row here and the row says where it goes; a connection
// with an On error (failure) condition is not a line and has no row. The text the author types is stored in the node's Lines property as JSON ({ edgeId, name, description } per
// line) and the fallback as a line name in FallbackLine; nothing else is stored, and no line name is fixed in code. The rules shown as messages are the server's, from routerRules.ts.
// Renaming the fallback line keeps it the fallback. Pure display plus property writes.

import type { ChangeEvent } from 'react';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { checkRouterConnections, readRouterEntries, ROUTER_FALLBACK_KEY, ROUTER_LINES_KEY, ROUTER_MAX_DESCRIPTION_LENGTH, ROUTER_MAX_LINES, ROUTER_MAX_NAME_LENGTH, ROUTER_NAME_PATTERN, type RouterLine } from '../../domain/nodeTypes/routerRules';

/** Props for the lines editor. */
export interface RouterLinesEditorProps {
  readonly node: GraphNode;
  readonly graph?: WorkflowGraph;
  readonly onPropertyChange: (key: string, value: string) => void;
}

const inputClass = 'border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink';

/**
 * Turns the editor's lines into the stored Lines text.
 * @param entries The lines in the order to store them.
 * @returns JSON text (a list of { edgeId, name, description }); an empty list is stored as empty text.
 */
function serialize(entries: readonly RouterLine[]): string {
  return entries.length === 0 ? '' : JSON.stringify(entries.map((e) => ({ edgeId: e.edgeId, name: e.name, description: e.description })));
}

/**
 * The Lines editor of a Router.
 * @param props The node, the graph (for its outgoing connections) and the change callback.
 * @returns The fieldset with one row per outgoing connection, plus any line left on a connection that no longer exists.
 * @remarks
 * Steps:
 * 1. Rows are the node's outgoing connections that are not On error; each shows where it goes and holds that line's name and description (blank until typed).
 * 2. Typing writes the whole Lines text again, in connection order; a row with neither name nor description is left out of the text.
 * 3. A line stored on a connection that is gone is listed last with a Remove button (the validator also reports it).
 * 4. Problems the server would report (too few lines, bad or repeated name, missing description, a connection without a line) show under the rows in plain words.
 */
export function RouterLinesEditor({ node, graph, onPropertyChange }: RouterLinesEditorProps) {
  const stored = readRouterEntries(node.properties[ROUTER_LINES_KEY]);
  const fallback = (node.properties[ROUTER_FALLBACK_KEY] ?? '').trim();
  const outgoing = (graph?.edges ?? []).filter((e) => e.fromNodeId === node.nodeId);
  const rows = outgoing.filter((e) => e.conditionType !== 'OnFailure');
  const rowIds = new Set(rows.map((e) => e.edgeId));
  const stale = stored.filter((s) => !rowIds.has(s.edgeId));
  const nameOf = (nodeId: string) => graph?.nodes.find((n) => n.nodeId === nodeId)?.displayName?.trim() || nodeId;
  const valueFor = (edgeId: string): RouterLine => stored.find((s) => s.edgeId === edgeId) ?? { edgeId, name: '', description: '' };
  const problems = checkRouterConnections(node.properties, outgoing).filter((p) => p.code !== 'ROUTER_FALLBACK_MISSING' && p.code !== 'ROUTER_FALLBACK_UNKNOWN');

  /** Writes one row's new values, keeping the fallback on the line when its name changes. */
  const change = (edgeId: string, patch: Partial<RouterLine>) => {
    const next: RouterLine[] = [];
    for (const edge of rows) {
      const current = edge.edgeId === edgeId ? { ...valueFor(edge.edgeId), ...patch } : valueFor(edge.edgeId);
      if (current.name !== '' || current.description !== '') next.push(current);
    }
    next.push(...stale);
    const old = valueFor(edgeId);
    onPropertyChange(ROUTER_LINES_KEY, serialize(next));
    if (patch.name !== undefined && old.name !== '' && old.name === fallback) onPropertyChange(ROUTER_FALLBACK_KEY, patch.name);
  };

  /** Removes a stored line whose connection no longer exists. */
  const removeStale = (edgeId: string) => {
    const remaining = stored.filter((s) => s.edgeId !== edgeId);
    const gone = stored.find((s) => s.edgeId === edgeId);
    onPropertyChange(ROUTER_LINES_KEY, serialize(remaining));
    if (gone && gone.name === fallback) onPropertyChange(ROUTER_FALLBACK_KEY, '');
  };

  return (
    <fieldset className="flex flex-col gap-2" data-testid="router-lines">
      <legend className="text-xs text-ink-soft">
        Lines<span className="text-danger"> *</span>
      </legend>
      <p className="text-xs text-ink-muted">One line for each connection leaving this step. The agent reads each description and picks exactly one name. At least 2, at most {ROUTER_MAX_LINES}.</p>
      {rows.length === 0 && (
        <p className="text-xs px-2 py-1 rounded-sm bg-warning-tint text-warning" data-testid="router-no-connections">
          Draw a connection from this step to the step that handles each case. Each connection becomes a line here.
        </p>
      )}
      {rows.map((edge, index) => {
        const line = valueFor(edge.edgeId);
        const nameId = `router-${node.nodeId}-${edge.edgeId}-name`;
        const descId = `router-${node.nodeId}-${edge.edgeId}-description`;
        const isFallback = line.name !== '' && line.name === fallback;
        const nameBad = line.name !== '' && !ROUTER_NAME_PATTERN.test(line.name);
        return (
          <div key={edge.edgeId} className="flex flex-col gap-1 rounded-sm border border-border p-2" data-testid={`router-line-${edge.edgeId}`}>
            <p className="text-xs text-ink-soft">
              Line {index + 1}, goes to <span className="font-semibold text-ink">{nameOf(edge.toNodeId)}</span>
              {isFallback && <span className="ml-1 rounded-sm bg-surface-2 px-1 text-ink"> fallback</span>}
            </p>
            <label htmlFor={nameId} className="text-xs text-ink-soft">
              Name
            </label>
            <input id={nameId} value={line.name} maxLength={ROUTER_MAX_NAME_LENGTH * 2} aria-invalid={nameBad} className={inputClass} onChange={(e: ChangeEvent<HTMLInputElement>) => change(edge.edgeId, { name: e.target.value })} />
            <label htmlFor={descId} className="text-xs text-ink-soft">
              Description (what belongs on this line)
            </label>
            <textarea id={descId} value={line.description} rows={2} maxLength={ROUTER_MAX_DESCRIPTION_LENGTH + 200} className={inputClass} onChange={(e: ChangeEvent<HTMLTextAreaElement>) => change(edge.edgeId, { description: e.target.value })} />
          </div>
        );
      })}
      {stale.map((line) => (
        <div key={line.edgeId} className="flex items-center justify-between gap-2 rounded-sm border border-danger bg-danger-tint px-2 py-1 text-xs text-danger" data-testid={`router-stale-${line.edgeId}`}>
          <span>The line {line.name !== '' ? `'${line.name}'` : ''} is on a connection that was removed.</span>
          <button type="button" className="rounded-sm border border-danger px-2 py-0.5" onClick={() => removeStale(line.edgeId)}>
            Remove line
          </button>
        </div>
      ))}
      {problems.length > 0 && (
        <div className="flex flex-col gap-1" role="alert" data-testid="router-line-problems">
          {problems.map((p, i) => (
            <p key={`${p.code}-${i}`} className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger">
              {p.message.charAt(0).toUpperCase() + p.message.slice(1)}
            </p>
          ))}
        </div>
      )}
    </fieldset>
  );
}

/** Props for the fallback picker. */
export interface RouterFallbackPickerProps {
  readonly node: GraphNode;
  readonly onPropertyChange: (key: string, value: string) => void;
}

/**
 * The fallback line chooser of a Router.
 * @param props The node and the change callback.
 * @returns A labelled select of the named lines, with the plain message that a fallback is required while none is chosen.
 * @remarks Steps: list the named lines; choosing one stores its name in FallbackLine; show "Pick the fallback line" (role alert) while the value is blank or names no line, the same rule the server uses to refuse publishing.
 */
export function RouterFallbackPicker({ node, onPropertyChange }: RouterFallbackPickerProps) {
  const lines = readRouterEntries(node.properties[ROUTER_LINES_KEY]).filter((l) => l.name !== '');
  const value = (node.properties[ROUTER_FALLBACK_KEY] ?? '').trim();
  const known = lines.some((l) => l.name === value);
  const id = `router-${node.nodeId}-fallback`;
  return (
    <div className="flex flex-col gap-1" data-testid="router-fallback">
      <label htmlFor={id} className="text-xs text-ink-soft">
        Fallback line<span className="text-danger"> *</span>
      </label>
      <select id={id} value={known ? value : ''} className={inputClass} onChange={(e: ChangeEvent<HTMLSelectElement>) => onPropertyChange(ROUTER_FALLBACK_KEY, e.target.value)}>
        <option value="">— choose a line —</option>
        {lines.map((l) => (
          <option key={l.edgeId} value={l.name}>
            {l.name}
          </option>
        ))}
      </select>
      {!known && (
        <p className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid="router-fallback-required">
          {value === '' ? 'Pick the fallback line: the line taken when the agent cannot decide. A Router cannot be published without one.' : 'The fallback line is not one of the lines drawn on this Router. Pick one of the lines.'}
        </p>
      )}
      <p className="text-xs text-ink-muted">Taken, with the reason &quot;fallback&quot; and a plain cause, when the model fails or times out, the answer is still not one of the lines after one repair, or the budget is used up.</p>
    </div>
  );
}
