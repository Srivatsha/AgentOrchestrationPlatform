// File: GraphDiffView.tsx
// Renders the structured result of diffGraphs (domain/versions/graphDiff.ts) as a plain list:
// nodes added / removed / changed (with exactly which properties changed), edges added / removed /
// changed, and a start-node change. Presentation only - all comparison logic is in the pure diff.

import type { EdgeDiff, GraphDiff, NodeDiff, NodeFieldChange } from '@/features/studio/domain/versions/graphDiff';

/** Props for {@link GraphDiffView}. */
export interface GraphDiffViewProps {
  readonly diff: GraphDiff;
  /** Label of the older version, e.g. "v2". */
  readonly olderLabel: string;
  /** Label of the newer version, e.g. "v5". */
  readonly newerLabel: string;
}

/** Shows a value, or a visible placeholder when it does not exist on that side. */
function show(value: string | undefined): string {
  return value === undefined ? '(none)' : value === '' ? '(empty)' : value;
}

/** Describes one attribute change of a node. */
function fieldLabel(change: NodeFieldChange): string {
  if (change.field === 'property') return `property "${change.key}"`;
  return change.field === 'nodeType' ? 'type' : 'display name';
}

/** One node diff entry. */
function NodeRow({ diff }: { diff: NodeDiff }) {
  if (diff.kind === 'added') {
    return (
      <li className="text-success">
        + Node <span className="font-mono">{diff.nodeId}</span> added ({diff.node.nodeType})
      </li>
    );
  }
  if (diff.kind === 'removed') {
    return (
      <li className="text-danger">
        - Node <span className="font-mono">{diff.nodeId}</span> removed ({diff.node.nodeType})
      </li>
    );
  }
  return (
    <li className="text-warning">
      ~ Node <span className="font-mono">{diff.nodeId}</span> changed
      <ul className="ml-4 mt-0.5 list-disc text-ink-soft">
        {diff.changes.map((c) => (
          <li key={`${c.field}:${c.key ?? ''}`}>
            {fieldLabel(c)}: <span className="font-mono">{show(c.before)}</span> {'->'} <span className="font-mono">{show(c.after)}</span>
          </li>
        ))}
      </ul>
    </li>
  );
}

/** One edge diff entry. */
function EdgeRow({ diff }: { diff: EdgeDiff }) {
  if (diff.kind === 'added') {
    return (
      <li className="text-success">
        + Edge <span className="font-mono">{diff.edgeId}</span> added ({diff.edge.fromNodeId} {'->'} {diff.edge.toNodeId}, {diff.edge.conditionType})
      </li>
    );
  }
  if (diff.kind === 'removed') {
    return (
      <li className="text-danger">
        - Edge <span className="font-mono">{diff.edgeId}</span> removed ({diff.edge.fromNodeId} {'->'} {diff.edge.toNodeId}, {diff.edge.conditionType})
      </li>
    );
  }
  return (
    <li className="text-warning">
      ~ Edge <span className="font-mono">{diff.edgeId}</span> changed: {diff.before.fromNodeId} {'->'} {diff.before.toNodeId} ({diff.before.conditionType}) becomes{' '}
      {diff.after.fromNodeId} {'->'} {diff.after.toNodeId} ({diff.after.conditionType})
    </li>
  );
}

/** Renders a version-to-version comparison. */
export function GraphDiffView({ diff, olderLabel, newerLabel }: GraphDiffViewProps) {
  return (
    <div className="text-xs" data-testid="graph-diff">
      <p className="mb-2 text-ink-soft">
        Changes from {olderLabel} to {newerLabel}.
      </p>
      {diff.isEmpty ? (
        <p className="text-ink-muted">No differences - these versions contain the same graph.</p>
      ) : (
        <div className="space-y-3">
          {diff.startNode && (
            <p className="text-warning">
              ~ Start node: <span className="font-mono">{diff.startNode.before}</span> {'->'} <span className="font-mono">{diff.startNode.after}</span>
            </p>
          )}
          <section>
            <h4 className="mb-1 font-semibold text-ink">Nodes</h4>
            {diff.nodes.length === 0 ? (
              <p className="text-ink-muted">No node changes.</p>
            ) : (
              <ul className="space-y-1">
                {diff.nodes.map((d) => (
                  <NodeRow key={`${d.kind}:${d.nodeId}`} diff={d} />
                ))}
              </ul>
            )}
          </section>
          <section>
            <h4 className="mb-1 font-semibold text-ink">Edges</h4>
            {diff.edges.length === 0 ? (
              <p className="text-ink-muted">No edge changes.</p>
            ) : (
              <ul className="space-y-1">
                {diff.edges.map((d) => (
                  <EdgeRow key={`${d.kind}:${d.edgeId}`} diff={d} />
                ))}
              </ul>
            )}
          </section>
        </div>
      )}
    </div>
  );
}
