// File: useCanvasController.ts
// The canvas's interaction brain, extracted from WorkflowStudioPage.tsx: node/edge SELECTION
// (including multi-select with a single "primary" node that drives the property editor), the
// two-click Connect mode, drag-to-connect / reconnect, fit-to-screen, search reveal, and the
// keyboard shortcuts (via useStudioKeyboardShortcuts). The page already carries autosave, publish,
// chat and validation wiring; this keeps the canvas interaction rules in one cohesive, testable-by-
// parts place instead of growing that file further.
//
// Every graph mutation goes through the supplied `dispatch` as a GraphAction, and any edit touching
// more than one node/edge is a single APPLY_BATCH so it is ONE undo step. Node POSITIONS are not
// graph state (see useCanvasLayout.ts) - nudge/paste write them through `layout`, not the reducer.

import { useCallback, useEffect, useMemo, useRef, useState, type RefObject } from 'react';
import type { WorkflowGraph } from '../domain/types';
import { computeCenterScroll, computeFit, computeNodeBounds, nudgePositions } from '../components/Canvas/canvasGeometry';
import type { GraphAction } from './graphHistoryReducer';
import { copySelection, planConnect, planDelete, planPaste, planReconnect, type GraphClipboard } from './graphSelectionOps';
import type { CanvasLayout } from './useCanvasLayout';
import { useStudioKeyboardShortcuts } from './useStudioKeyboardShortcuts';

/** Breathing room (CSS px) around the graph after "Fit to screen". */
const FIT_PADDING_PX = 48;
/** Fit never enlarges past 100%: blowing a two-node graph up to 200% is not "fitting", it is zooming. */
const FIT_MAX_ZOOM = 1;
/** Diagonal offset per paste, so repeated pastes cascade instead of stacking invisibly. */
const PASTE_OFFSET_STEP = 30;

/** Selection state: the set plus the one "primary" node whose properties the editor shows. */
interface SelectionState {
  readonly ids: ReadonlySet<string>;
  readonly primary: string | null;
}

const EMPTY_SELECTION: SelectionState = { ids: new Set(), primary: null };

/** Inputs for {@link useCanvasController}. */
export interface UseCanvasControllerOptions {
  readonly graph: WorkflowGraph;
  readonly dispatch: (action: GraphAction) => void;
  readonly undo: () => void;
  readonly redo: () => void;
  readonly layout: CanvasLayout;
  readonly zoom: number;
  readonly setZoom: (zoom: number) => void;
  readonly minZoom: number;
  /** The two-click Connect mode, whose state lives in the page because the toolbar toggles it. */
  readonly connectMode: boolean;
  readonly pendingSourceNodeId: string | null;
  readonly setPendingSourceNodeId: (nodeId: string | null) => void;
  /** The page's scrolling canvas viewport (fit and reveal scroll it). */
  readonly scrollRef: RefObject<HTMLDivElement | null>;
  /** The search input, focused by Ctrl+F. */
  readonly searchInputRef: RefObject<HTMLInputElement | null>;
}

/**
 * Wires selection, connect, fit, search and shortcuts for the canvas.
 *
 * Steps:
 * 1. Selection is one state object so set + primary can never disagree. `setSelectedNodeId` keeps
 *    the old single-select signature so the page's other code (validation click, add-node) works
 *    unchanged; it replaces the whole selection.
 * 2. handleSelectNode: in Connect mode, the click is a connect click exactly as before (modifier
 *    keys ignored, so multi-select cannot break it); otherwise Shift/Ctrl toggles, a plain click
 *    replaces.
 * 3. Stale ids (node deleted / undone away) are filtered out of what is exposed, so nothing
 *    downstream sees a selected node that no longer exists.
 * 4. Shortcuts: each handler returns whether it acted, so the browser default is only suppressed
 *    when it did.
 */
export function useCanvasController({
  graph,
  dispatch,
  undo,
  redo,
  layout,
  zoom,
  setZoom,
  minZoom,
  connectMode,
  pendingSourceNodeId,
  setPendingSourceNodeId,
  scrollRef,
  searchInputRef,
}: UseCanvasControllerOptions) {
  const [selection, setSelection] = useState<SelectionState>(EMPTY_SELECTION);
  const [selectedEdgeId, setSelectedEdgeId] = useState<string | null>(null);

  const existingNodeIds = useMemo(() => new Set(graph.nodes.map((n) => n.nodeId)), [graph]);
  const selectedNodeIds = useMemo(() => {
    const live = new Set(Array.from(selection.ids).filter((id) => existingNodeIds.has(id)));
    return live.size === selection.ids.size ? selection.ids : live;
  }, [selection.ids, existingNodeIds]);
  const selectedNodeId = selection.primary !== null && existingNodeIds.has(selection.primary) ? selection.primary : null;

  const setSelectedNodeId = useCallback((nodeId: string | null) => {
    setSelection(nodeId === null ? EMPTY_SELECTION : { ids: new Set([nodeId]), primary: nodeId });
  }, []);

  const clearSelection = useCallback(() => {
    setSelection(EMPTY_SELECTION);
    setSelectedEdgeId(null);
  }, []);

  /** Node click: connect-mode flow, additive toggle, or plain select. */
  function handleSelectNode(nodeId: string, additive = false): void {
    if (!connectMode) {
      if (additive) {
        setSelection((prev) => {
          const ids = new Set(prev.ids);
          if (ids.delete(nodeId)) {
            const primary = prev.primary === nodeId ? (Array.from(ids).pop() ?? null) : prev.primary;
            return { ids, primary };
          }
          ids.add(nodeId);
          return { ids, primary: nodeId };
        });
      } else {
        setSelectedNodeId(nodeId);
      }
      setSelectedEdgeId(null);
      return;
    }

    if (pendingSourceNodeId === null) {
      setPendingSourceNodeId(nodeId);
      return;
    }

    if (pendingSourceNodeId === nodeId) {
      setPendingSourceNodeId(null);
      return;
    }

    const existingEdgeIds = new Set(graph.edges.map((e) => e.edgeId));
    let n = 1;
    let edgeId = `e-${pendingSourceNodeId}-${nodeId}-${n}`;
    while (existingEdgeIds.has(edgeId)) {
      n += 1;
      edgeId = `e-${pendingSourceNodeId}-${nodeId}-${n}`;
    }

    dispatch({ type: 'ADD_EDGE', edge: { edgeId, fromNodeId: pendingSourceNodeId, toNodeId: nodeId, conditionType: 'Always' } });
    setPendingSourceNodeId(null);
  }

  /** Selects an edge for the EdgeInspector, clearing any node selection (the two inspectors are mutually exclusive). */
  function handleSelectEdge(edgeId: string): void {
    setSelectedEdgeId(edgeId);
    setSelection(EMPTY_SELECTION);
  }

  /** Marquee result, or a drag that began on an unselected node. Empty + non-additive clears the node selection. */
  function handleSetNodeSelection(nodeIds: readonly string[], additive: boolean): void {
    setSelection((prev) => {
      const ids = new Set(additive ? prev.ids : []);
      for (const id of nodeIds) ids.add(id);
      const primary = nodeIds.length > 0 ? nodeIds[nodeIds.length - 1] : additive ? prev.primary : null;
      return { ids, primary };
    });
    if (nodeIds.length > 0) setSelectedEdgeId(null);
  }

  /** Empty-canvas click. */
  function handleClearSelection(): void {
    clearSelection();
  }

  /** Drag-to-connect drop: creates an Always edge, refusing self-edges and duplicates, and selects the new edge so its handles/condition are immediately reachable. */
  function handleConnectNodes(fromNodeId: string, toNodeId: string): void {
    const action = planConnect(graph, fromNodeId, toNodeId);
    if (!action || action.type !== 'ADD_EDGE') return;
    dispatch(action);
    setSelectedEdgeId(action.edge.edgeId);
    setSelection(EMPTY_SELECTION);
  }

  /** Edge-end drop: REMOVE_EDGE + ADD_EDGE as ONE undo step. */
  function handleReconnectEdge(edgeId: string, end: 'from' | 'to', newNodeId: string): void {
    const actions = planReconnect(graph, edgeId, end, newNodeId);
    if (!actions) return;
    dispatch({ type: 'APPLY_BATCH', actions });
  }

  // --- fit / reveal -----------------------------------------------------------------------------
  /** Scroll to apply once the zoom change from "Fit" has been committed (the scrollable size only grows/shrinks after re-render). */
  const pendingScrollRef = useRef<{ left: number; top: number } | null>(null);

  useEffect(() => {
    const pending = pendingScrollRef.current;
    const scroller = scrollRef.current;
    if (pending && scroller) {
      scroller.scrollTo({ left: pending.left, top: pending.top });
      pendingScrollRef.current = null;
    }
  }, [zoom, scrollRef]);

  /** Zooms so the whole graph fits in the viewport. */
  function handleFitToScreen(): void {
    const scroller = scrollRef.current;
    if (!scroller) return;
    const fit = computeFit(
      computeNodeBounds(layout.positions),
      { width: scroller.clientWidth, height: scroller.clientHeight },
      { padding: FIT_PADDING_PX, minZoom, maxZoom: FIT_MAX_ZOOM },
    );
    if (!fit) return;
    if (fit.zoom === zoom) {
      scroller.scrollTo({ left: fit.scrollLeft, top: fit.scrollTop });
      return;
    }
    pendingScrollRef.current = { left: fit.scrollLeft, top: fit.scrollTop };
    setZoom(fit.zoom);
  }

  /** Search pick: select just that node and scroll it to the middle of the viewport. */
  function handlePickSearchNode(nodeId: string): void {
    setSelectedNodeId(nodeId);
    setSelectedEdgeId(null);
    const position = layout.positions.get(nodeId);
    const scroller = scrollRef.current;
    if (position && scroller) {
      scroller.scrollTo(computeCenterScroll(position, zoom, { width: scroller.clientWidth, height: scroller.clientHeight }));
    }
  }

  // --- clipboard & shortcuts --------------------------------------------------------------------
  /** In-memory clipboard (survives switching workflows within the session; the system clipboard is deliberately not touched). */
  const clipboardRef = useRef<GraphClipboard | null>(null);
  const pasteCountRef = useRef(0);

  /** Pastes a copied selection with new ids, offset so it doesn't land exactly on the original. Returns whether anything was pasted. */
  function pasteClip(clip: GraphClipboard, step: number): boolean {
    const plan = planPaste(clip, graph, { x: PASTE_OFFSET_STEP * step, y: PASTE_OFFSET_STEP * step });
    if (plan.actions.length === 0) return false;
    dispatch({ type: 'APPLY_BATCH', actions: plan.actions });
    layout.setNodePositions(plan.positions);
    setSelection({ ids: new Set(plan.newNodeIds), primary: plan.newNodeIds[plan.newNodeIds.length - 1] ?? null });
    setSelectedEdgeId(null);
    return true;
  }

  useStudioKeyboardShortcuts({
    delete: () => {
      const actions = planDelete(graph, selectedNodeIds, selectedEdgeId);
      if (actions.length === 0) return false;
      dispatch(actions.length === 1 ? actions[0] : { type: 'APPLY_BATCH', actions });
      clearSelection();
      return true;
    },
    undo: () => {
      undo();
      return true;
    },
    redo: () => {
      redo();
      return true;
    },
    copy: () => {
      // Leave ordinary text copying alone when the user has highlighted text somewhere.
      if (!(window.getSelection()?.isCollapsed ?? true)) return false;
      const clip = copySelection(graph, selectedNodeIds, layout.positions);
      if (!clip) return false;
      clipboardRef.current = clip;
      pasteCountRef.current = 0;
      return true;
    },
    paste: () => {
      if (!clipboardRef.current) return false;
      pasteCountRef.current += 1;
      return pasteClip(clipboardRef.current, pasteCountRef.current);
    },
    duplicate: () => {
      const clip = copySelection(graph, selectedNodeIds, layout.positions);
      return clip ? pasteClip(clip, 1) : false;
    },
    selectAll: () => {
      if (graph.nodes.length === 0) return false;
      setSelection({ ids: new Set(graph.nodes.map((n) => n.nodeId)), primary: graph.nodes[graph.nodes.length - 1].nodeId });
      setSelectedEdgeId(null);
      return true;
    },
    escape: () => {
      const hadSomething = selectedNodeIds.size > 0 || selectedEdgeId !== null || pendingSourceNodeId !== null;
      clearSelection();
      setPendingSourceNodeId(null);
      return hadSomething;
    },
    find: () => {
      searchInputRef.current?.focus();
      searchInputRef.current?.select();
      return true;
    },
    nudge: ({ direction, coarse }) => {
      if (selectedNodeIds.size === 0) return false;
      layout.setNodePositions(nudgePositions(layout.positions, selectedNodeIds, direction, coarse));
      return true;
    },
  });

  return {
    selectedNodeId,
    selectedNodeIds,
    selectedEdgeId,
    setSelectedNodeId,
    setSelectedEdgeId,
    handleSelectNode,
    handleSelectEdge,
    handleSetNodeSelection,
    handleClearSelection,
    handleConnectNodes,
    handleReconnectEdge,
    handleFitToScreen,
    handlePickSearchNode,
  };
}
