/**
 * File: RunGraphPane.tsx
 * The left pane of the run detail page: the workflow graph of the version the run executed, drawn on
 * Studio's own GraphCanvas in read-only mode, with a status overlay per node and the taken edges
 * highlighted. Pan (scroll, or drag the minimap), zoom, fit, the minimap and the legend sit on the canvas.
 * Clicking a node reports it upward (the page holds the selection in `?step=`); a selected node is
 * scrolled into view.
 *
 * It owns its own loading, empty, error and permission states, and none of them hides the timeline pane:
 * a person without `workflows.view` still reads the run (the Registry's 403 becomes a plain sentence here).
 * The overlay is a pure function of the timeline (`deriveRunOverlay`), so it follows the page's existing
 * polling with no timer of its own, and stops when that polling stops at a final state.
  * Updated 2026-11-25 (build-canvas-connectors): Ctrl/Cmd+wheel and trackpad pinch zoom toward the pointer (the package's
 * useWheelZoom), within this pane's own zoom bounds; a plain wheel still scrolls.
  * Updated 2026-11-28 (build-studio-loop-frame): a For Each is drawn as its frame, with "Row n of m, x done, y failed", a thin progress
 * bar and a "k of m done" pill on each body step (`loopProgress`, derived from the timeline already polled). Collapse works here too.
 * Updated 2026-11-12 (owner request): the minimap and zoom controls sit in the bottom-right corner, and the canvas
 * suppresses text selection so clicking or dragging never highlights node labels.
 */
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { GraphCanvas } from '@/features/studio/components/Canvas/GraphCanvas';
import { CanvasMinimap } from '@/features/studio/components/Canvas/CanvasMinimap';
import { computeContentSize, NODE_HEIGHT, NODE_WIDTH, useWheelZoom } from '@flow-canvas';
import { buildNodeTypeRegistry } from '@/features/studio/domain/nodeTypes/registry';
import type { RunOverlay } from '@/features/studio/domain/runs/runOverlay';
import type { LoopProgress } from '@/features/studio/domain/runs/loopProgress';
import type { RunGraphState } from './hooks/useRunGraph';
import { Button, EmptyState } from '@/shared/ui';
import { RunGraphLegend } from './RunGraphLegend';

const MIN_ZOOM = 0.3;
const MAX_ZOOM = 2;
const ZOOM_STEP = 0.1;

/** The node types are only read for category and labels here, so the offline registry (no connector list) is enough. */
const NODE_TYPES = buildNodeTypeRegistry([]);

/** No node has a blocking issue on a finished version; one shared empty set keeps the canvas props stable. */
const NO_ISSUES: ReadonlySet<string> = new Set();

/** Props for {@link RunGraphPane}. */
export interface RunGraphPaneProps {
  /** The pinned version's graph and layout, from `useRunGraph` (the page holds it so the drawer can read node details too). */
  state: RunGraphState;
  versionNumber: number | null;
  /** How every node and edge is drawn for the run, from `deriveRunOverlay`; null before the graph is known. */
  overlay: RunOverlay | null;
  /** How far each For Each has got, by loop node id; drawn on the loop's frame and body steps. */
  loopProgress?: ReadonlyMap<string, LoopProgress>;
  /** The node highlighted (from `?step=`), or null. */
  selectedNodeId: string | null;
  onSelectNode: (nodeId: string) => void;
  onClearSelection: () => void;
  /** Rendered over the pane's right edge (the step details drawer). */
  children?: ReactNode;
}

/**
 * Renders the graph pane.
 * @param props See {@link RunGraphPaneProps}.
 * @returns The pane: a state message, or the read-only canvas with its overlays.
 * @remarks
 * Steps:
 * 1. Take the pinned version's graph and saved layout from `state`.
 * 2. Show loading, a permission message (403), a not-found or error message, or an empty message for a graph with no nodes.
 * 3. Otherwise draw the read-only canvas; fit the graph once when it first appears.
 * 4. When the selection changes, scroll that node to the centre of the visible canvas.
 */
export function RunGraphPane({ state, versionNumber, overlay, loopProgress, selectedNodeId, onSelectNode, onClearSelection, children }: RunGraphPaneProps) {
  const scrollRef = useRef<HTMLDivElement>(null);
  const [zoom, setZoom] = useState(1);
  const fitted = useRef(false);
  // Ctrl/Cmd+wheel and pinch zoom toward the pointer on this pane only; a plain wheel scrolls.
  useWheelZoom({ viewportRef: scrollRef, zoom, onZoomChange: setZoom, minZoom: MIN_ZOOM, maxZoom: MAX_ZOOM });

  const selectedSet = useMemo(() => new Set(selectedNodeId ? [selectedNodeId] : []), [selectedNodeId]);

  /** Chooses the zoom at which the whole graph fits the visible canvas (never above 100%). */
  function fit(): void {
    if (state.status !== 'ready') return;
    const box = scrollRef.current;
    const content = computeContentSize(state.positions);
    const w = box?.clientWidth ?? 0;
    const h = box?.clientHeight ?? 0;
    if (!w || !h) return;
    const next = Math.min(1, w / content.width, h / content.height);
    setZoom(Math.max(MIN_ZOOM, Math.round(next * 100) / 100));
  }

  useEffect(() => {
    if (state.status === 'ready' && !fitted.current) {
      fitted.current = true;
      fit();
    }
    // fit reads the latest state through the closure; it runs once per mounted graph.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [state.status]);

  useEffect(() => {
    if (state.status !== 'ready' || !selectedNodeId) return;
    const position = state.positions.get(selectedNodeId);
    const box = scrollRef.current;
    if (!position || !box || typeof box.scrollTo !== 'function') return;
    box.scrollTo({
      left: Math.max(0, (position.x + NODE_WIDTH / 2) * zoom - box.clientWidth / 2),
      top: Math.max(0, (position.y + NODE_HEIGHT / 2) * zoom - box.clientHeight / 2),
      behavior: 'smooth',
    });
    // Zoom is deliberately not a dependency: changing zoom must not yank the view back to the node.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedNodeId, state.status]);

  if (state.status === 'loading') {
    return (
      <p className="p-4 text-sm text-ink-soft" role="status" data-testid="run-graph-loading">
        Loading the workflow graph…
      </p>
    );
  }

  if (state.status === 'error') {
    const forbidden = state.error.status === 403;
    return (
      <div className="p-4" data-testid="run-graph-error">
        <EmptyState
          title={forbidden ? 'The graph is not available to you' : state.error.kind === 'not-found' ? 'The graph could not be found' : 'The graph could not be loaded'}
          description={
            forbidden
              ? 'Drawing the workflow needs the permission to view workflows (workflows.view). The timeline beside this pane still shows every step of the run.'
              : state.error.kind === 'not-found'
                ? `The version${versionNumber !== null ? ` (v${versionNumber})` : ''} this run used is not visible. The workflow may have been deleted. The timeline still shows every step.`
                : `${state.error.message} The timeline still shows every step.`
          }
        />
      </div>
    );
  }

  if (state.graph.nodes.length === 0) {
    return (
      <div className="p-4" data-testid="run-graph-empty">
        <EmptyState title="This version has no steps" description="There is nothing to draw for this run." />
      </div>
    );
  }

  const zoomIn = () => setZoom((z) => Math.min(MAX_ZOOM, Math.round((z + ZOOM_STEP) * 100) / 100));
  const zoomOut = () => setZoom((z) => Math.max(MIN_ZOOM, Math.round((z - ZOOM_STEP) * 100) / 100));

  return (
    <div className="relative flex h-full min-h-[22rem] min-w-0 flex-1 flex-col" data-testid="run-graph-pane">
      <p className="px-3 pt-2 text-xs text-ink-soft" data-testid="run-graph-caption">
        {versionNumber !== null ? `Version v${versionNumber}, the version this run executed` : 'The version this run executed'}
        {state.layoutSource === 'saved' ? ', in the layout saved in Studio.' : ', in automatic layout.'}
      </p>
      <div className="relative min-h-0 flex-1">
        <div ref={scrollRef} className="absolute inset-0 select-none overflow-auto" data-testid="run-graph-scroll">
          <GraphCanvas
            graph={state.graph}
            nodeTypes={NODE_TYPES}
            positions={state.positions}
            selectedNodeIds={selectedSet}
            selectedEdgeId={null}
            nodeIdsWithBlockingIssues={NO_ISSUES}
            onSelectNode={(nodeId) => onSelectNode(nodeId)}
            onSelectEdge={() => undefined}
            onSetNodeSelection={() => undefined}
            onClearSelection={onClearSelection}
            onAddNextNode={() => undefined}
            onConnectNodes={() => undefined}
            onReconnectEdge={() => undefined}
            onMoveNodes={() => undefined}
            direction={state.direction}
            zoom={zoom}
            readOnly
            runOverlay={overlay?.nodes}
            takenEdgeIds={overlay?.takenEdgeIds}
            loopProgress={loopProgress}
          />
        </div>
        <div className="pointer-events-none absolute bottom-3 right-3 flex flex-col items-end gap-2">
          <div className="pointer-events-auto">
            <CanvasMinimap positions={state.positions} selectedNodeIds={selectedSet} zoom={zoom} scrollRef={scrollRef} />
          </div>
          <div className="pointer-events-auto flex items-center gap-1 rounded-md border border-border bg-surface p-1 shadow-sm" role="toolbar" aria-label="Zoom">
            <Button variant="ghost" size="icon-sm" onClick={zoomOut} disabled={zoom <= MIN_ZOOM} aria-label="Zoom out" title="Zoom out">
              −
            </Button>
            <Button variant="ghost" size="sm" onClick={() => setZoom(1)} aria-label="Reset zoom to 100%" title="Reset zoom" className="min-w-[3.5rem]">
              {Math.round(zoom * 100)}%
            </Button>
            <Button variant="ghost" size="icon-sm" onClick={zoomIn} disabled={zoom >= MAX_ZOOM} aria-label="Zoom in" title="Zoom in">
              +
            </Button>
            <Button variant="ghost" size="sm" onClick={fit} aria-label="Fit graph to the pane" title="Fit to pane">
              Fit
            </Button>
          </div>
        </div>
        {children}
      </div>
      <div className="px-3 pb-3 pt-2">
        <RunGraphLegend />
      </div>
    </div>
  );
}
