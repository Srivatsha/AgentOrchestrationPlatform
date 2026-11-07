// File: ReadOnlyGraphView.tsx
// A read-only structural view of one version's graph: start node, every node (id, type, name,
// properties) and every edge. Deliberately NOT the editable canvas: reusing GraphCanvas here would
// expose its add/connect/drag affordances on a version that must stay immutable, and keeping this a
// plain list means a historic version can be inspected without any chance of editing it.

import type { WorkflowGraph } from '../../studio/domain/types';

/** Props for {@link ReadOnlyGraphView}. */
export interface ReadOnlyGraphViewProps {
  readonly graph: WorkflowGraph;
}

/** Renders a graph as read-only text. */
export function ReadOnlyGraphView({ graph }: ReadOnlyGraphViewProps) {
  return (
    <div className="space-y-3 text-xs" data-testid="readonly-graph">
      <p className="text-ink-soft">
        Start node: <span className="font-mono text-ink">{graph.startNodeId}</span>
      </p>
      <section>
        <h4 className="mb-1 font-semibold text-ink">Nodes ({graph.nodes.length})</h4>
        <ul className="space-y-1.5">
          {graph.nodes.map((n) => (
            <li key={n.nodeId} className="rounded-sm border border-line bg-surface p-2">
              <div>
                <span className="font-mono text-ink">{n.nodeId}</span> <span className="text-ink-muted">({n.nodeType})</span>
                {n.displayName ? <span className="text-ink-soft"> - {n.displayName}</span> : null}
              </div>
              {Object.keys(n.properties).length > 0 && (
                <dl className="mt-1 grid grid-cols-[auto_1fr] gap-x-2 text-ink-soft">
                  {Object.entries(n.properties).map(([k, v]) => (
                    <div key={k} className="contents">
                      <dt className="font-mono">{k}</dt>
                      <dd className="break-all font-mono">{v}</dd>
                    </div>
                  ))}
                </dl>
              )}
            </li>
          ))}
        </ul>
      </section>
      <section>
        <h4 className="mb-1 font-semibold text-ink">Edges ({graph.edges.length})</h4>
        {graph.edges.length === 0 ? (
          <p className="text-ink-muted">No edges.</p>
        ) : (
          <ul className="space-y-0.5 font-mono text-ink-soft">
            {graph.edges.map((e) => (
              <li key={e.edgeId}>
                {e.fromNodeId} {'->'} {e.toNodeId} <span className="text-ink-muted">({e.conditionType})</span>
              </li>
            ))}
          </ul>
        )}
      </section>
    </div>
  );
}
