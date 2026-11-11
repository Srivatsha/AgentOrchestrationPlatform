/**
 * File: ReadOnlyGraphView.tsx
 * A read-only structural view of one version's graph: the start node, every node as a card (coloured
 * type badge, id, name, properties) and every edge. Deliberately NOT the editable canvas: reusing
 * GraphCanvas here would expose its add/connect/drag affordances on a version that must stay immutable,
 * and keeping this a plain list means a historic version can be inspected without any chance of editing it.
 *
 * Updated (build-code-viewer): node cards carry a type badge coloured through one node-type-to-token
 * mapping, start and terminal nodes are marked, property keys and values use the syntax tokens, URLs are
 * links that open in a new tab, and JSON, expressions and code are shown in a CodeBlock. Values are
 * shown exactly as stored; nothing is rewritten.
 */
import { CodeBlock } from '../../components/ui/CodeBlock';
import { JsonView } from '../../components/ui/JsonView';
import { TOKEN_CLASS } from '../../components/ui/code/tokens';
import type { GraphNode, WorkflowGraph } from '../../studio/domain/types';
import { describeProperty, nodeTypeBadgeClass, TERMINAL_NODE_TYPE } from './nodeTypeStyle';

/** Props for {@link ReadOnlyGraphView}. */
export interface ReadOnlyGraphViewProps {
  readonly graph: WorkflowGraph;
}

/**
 * One property row: a coloured key and its value as a link, an inline coloured value, or a code block.
 * @param props The property key and its exact stored value.
 * @returns The `dt`/`dd` pair (as a `contents` wrapper so the grid lays them out).
 */
function PropertyRow({ name, value }: { name: string; value: string }) {
  const display = describeProperty(name, value);
  return (
    <div className="contents">
      <dt className={`font-mono ${TOKEN_CLASS.key}`}>{name}</dt>
      <dd className="min-w-0 font-mono">
        {display.mode === 'link' ? (
          <a href={display.href} target="_blank" rel="noopener noreferrer" className={`break-all underline underline-offset-2 hover:no-underline ${TOKEN_CLASS.key}`}>
            {value}
          </a>
        ) : display.mode === 'inline' ? (
          <span className={`break-all ${TOKEN_CLASS[display.kind]}`}>{value}</span>
        ) : display.language === 'json' ? (
          <JsonView value={value} label={`${name} value`} lineNumbers={false} maxLines={40} toolbar={false} maxHeightClass="max-h-64" />
        ) : (
          <CodeBlock code={value} language={display.language} label={`${name} value`} lineNumbers={false} maxLines={40} defaultWrap toolbar={false} maxHeightClass="max-h-64" />
        )}
      </dd>
    </div>
  );
}

/**
 * One node card.
 * @param props The node and whether it is the graph's start node.
 * @returns The card.
 */
function NodeCard({ node, isStart }: { node: GraphNode; isStart: boolean }) {
  const entries = Object.entries(node.properties);
  const isTerminal = node.nodeType === TERMINAL_NODE_TYPE;
  return (
    <li className="rounded-md border border-line bg-surface p-2" data-testid={`graph-node-${node.nodeId}`}>
      <div className="flex flex-wrap items-center gap-1.5">
        <span className={`rounded-full px-2 py-0.5 font-mono text-xs ${nodeTypeBadgeClass(node.nodeType)}`}>{node.nodeType}</span>
        <span className="font-mono font-medium text-ink">{node.nodeId}</span>
        {node.displayName ? <span className="text-ink-soft">- {node.displayName}</span> : null}
        {isStart && <span className="rounded-full bg-accent-tint px-2 py-0.5 text-xs font-medium text-ink">Start</span>}
        {isTerminal && <span className="rounded-full bg-surface-2 px-2 py-0.5 text-xs font-medium text-ink">End</span>}
      </div>
      {entries.length > 0 && (
        <dl className="mt-2 grid grid-cols-[auto_1fr] items-start gap-x-3 gap-y-1">
          {entries.map(([k, v]) => (
            <PropertyRow key={k} name={k} value={v} />
          ))}
        </dl>
      )}
    </li>
  );
}

/**
 * Renders a graph as read-only, coloured cards and an edge list.
 * @param props See {@link ReadOnlyGraphViewProps}.
 * @returns The view.
 */
export function ReadOnlyGraphView({ graph }: ReadOnlyGraphViewProps) {
  return (
    <div className="space-y-3 text-xs" data-testid="readonly-graph">
      <p className="text-ink-soft">
        Start node: <span className={`font-mono ${TOKEN_CLASS.string}`}>{graph.startNodeId}</span>
      </p>
      <section>
        <h4 className="mb-1 font-semibold text-ink">Nodes ({graph.nodes.length})</h4>
        <ul className="space-y-2">
          {graph.nodes.map((n) => (
            <NodeCard key={n.nodeId} node={n} isStart={n.nodeId === graph.startNodeId} />
          ))}
        </ul>
      </section>
      <section>
        <h4 className="mb-1 font-semibold text-ink">Edges ({graph.edges.length})</h4>
        {graph.edges.length === 0 ? (
          <p className="text-ink-soft">No edges.</p>
        ) : (
          <ul className="space-y-0.5 font-mono">
            {graph.edges.map((e) => (
              <li key={e.edgeId}>
                <span className={TOKEN_CLASS.string}>{e.fromNodeId}</span> <span className={TOKEN_CLASS.punct}>→</span>{' '}
                <span className={TOKEN_CLASS.string}>{e.toNodeId}</span> <span className={TOKEN_CLASS.punct}>({e.conditionType})</span>
              </li>
            ))}
          </ul>
        )}
      </section>
    </div>
  );
}
