/**
 * File: harness-loop.tsx
 * Dev-only screenshot harness for the For Each frame (run page loop frame fix). Renders the real RunGraphPane (run page) or the real
 * GraphCanvas (Studio, no run) on the shared rows loop graph. Query: `?view=run|studio&dir=vertical|horizontal&theme=light|dark`.
 * It lives outside `src` and is never built into the Console.
 */
import { createRoot } from 'react-dom/client';
import '@/shared/theme/fonts.css';
import '@/index.css';
import { RunGraphPane } from '@/features/runs/RunGraphPane';
import { GraphCanvas } from '@/features/studio/components/Canvas/GraphCanvas';
import { computeLayout } from '@/features/studio/components/Canvas/layout';
import { buildNodeTypeRegistry } from '@/features/studio/domain/nodeTypes/registry';
import { rowsLoopGraph } from '@/features/studio/domain/loops/loopFixtures';
import type { LoopProgress } from '@/features/studio/domain/runs/loopProgress';
import type { RunNodeOverlay } from '@/features/studio/domain/runs/runOverlay';

const params = new URLSearchParams(window.location.search);
const view = params.get('view') ?? 'run';
const direction = params.get('dir') === 'horizontal' ? 'horizontal' : 'vertical';
document.documentElement.dataset.theme = params.get('theme') ?? 'light';

const graph = rowsLoopGraph();
const positions = computeLayout(graph, direction);
const overlay = {
  nodes: new Map<string, RunNodeOverlay>(graph.nodes.map((n) => [n.nodeId, 'done'])),
  takenEdgeIds: new Set(graph.edges.map((e) => e.edgeId)),
};
const loopProgress = new Map<string, LoopProgress>([
  ['loop', { loopNodeId: 'loop', done: 8, failed: 0, current: 8, total: 8, text: 'Row 8 of 8, 8 done, 0 failed', stepPills: new Map([['a', '8 of 8 done'], ['b', '8 of 8 done']]) }],
]);
const noop = () => undefined;

createRoot(document.getElementById('root')!).render(
  <div style={{ width: 1000, height: 760 }} className="bg-surface">
    {view === 'run' ? (
      <RunGraphPane state={{ status: 'ready', graph, positions, direction, layoutSource: 'saved' }} versionNumber={6} overlay={overlay} loopProgress={loopProgress} selectedNodeId={null} onSelectNode={noop} onClearSelection={noop} />
    ) : (
      <div className="relative h-full w-full overflow-auto">
        <GraphCanvas
          graph={graph}
          nodeTypes={buildNodeTypeRegistry([])}
          positions={positions}
          selectedNodeIds={new Set()}
          selectedEdgeId={null}
          nodeIdsWithBlockingIssues={new Set()}
          onSelectNode={noop}
          onSelectEdge={noop}
          onSetNodeSelection={noop}
          onClearSelection={noop}
          onAddNextNode={noop}
          onConnectNodes={noop}
          onReconnectEdge={noop}
          onMoveNodes={noop}
          direction={direction}
          zoom={1}
        />
      </div>
    )}
  </div>,
);
