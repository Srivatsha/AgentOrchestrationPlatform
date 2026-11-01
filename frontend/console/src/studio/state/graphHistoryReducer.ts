// File: graphHistoryReducer.ts
// The pure, framework-free undo/redo reducer over a WorkflowGraph document - deliberately
// separated from the React hook that wraps it (useGraphStore.ts) so this chunk's own Definition of
// Done ("Undo/redo operates on the graph document model, not DOM state") is directly, trivially
// testable: every test here constructs a HistoryState, dispatches an action, and asserts on the
// resulting WorkflowGraph value - no DOM, no React, no canvas in the loop at all.

import type { EdgeConditionType, GraphEdge, GraphNode, WorkflowGraph } from '../domain/types';

/** The undo/redo history stack wrapping the live graph document. */
export interface HistoryState {
  readonly past: readonly WorkflowGraph[];
  readonly present: WorkflowGraph;
  readonly future: readonly WorkflowGraph[];
}

/** Every mutation the canvas/property editor/toolbar can make to the graph document. */
export type GraphAction =
  | { type: 'LOAD_GRAPH'; graph: WorkflowGraph }
  | { type: 'ADD_NODE'; node: GraphNode }
  /** Added 2026-10-30 (Workflow Studio UX pass): the inline "add next step" popover's own action
   * (AddNextNodeMenu.tsx) - adds a node AND the edge connecting it from an existing node in one
   * atomic history step, so one Undo removes the whole "added step" the author just took, not just
   * half of it. */
  | { type: 'ADD_NODE_WITH_EDGE'; node: GraphNode; edge: GraphEdge }
  | { type: 'UPDATE_NODE_PROPERTIES'; nodeId: string; properties: Record<string, string>; displayName?: string }
  | { type: 'REMOVE_NODE'; nodeId: string }
  | { type: 'ADD_EDGE'; edge: GraphEdge }
  | { type: 'UPDATE_EDGE_CONDITION'; edgeId: string; conditionType: EdgeConditionType }
  | { type: 'REMOVE_EDGE'; edgeId: string }
  | { type: 'SET_START_NODE'; nodeId: string }
  /** Added 2026-11-01, per the user's own request: "based on the chat box, ai should be able to
   * build/edit/update the workflow nodes." Applies several sub-actions as ONE atomic history step
   * - the AI assistant's whole proposed change set undoes in a single Undo, not one press per
   * node/edge it touched, the same "one logical user action, one undo step" precedent
   * ADD_NODE_WITH_EDGE already established for the inline add-next flow. Sub-actions never
   * include LOAD_GRAPH/UNDO/REDO/APPLY_BATCH itself - see applyGraphEdit's own exclusion. */
  | { type: 'APPLY_BATCH'; actions: readonly Exclude<GraphAction, { type: 'LOAD_GRAPH' | 'UNDO' | 'REDO' | 'APPLY_BATCH' }>[] }
  | { type: 'UNDO' }
  | { type: 'REDO' };

/** Builds the initial history state for a given starting graph (e.g. an empty graph or the atlas fixture). */
export function createInitialHistory(graph: WorkflowGraph): HistoryState {
  return { past: [], present: graph, future: [] };
}

/**
 * The reducer: every graph-mutating action pushes the PREVIOUS present onto `past` and clears
 * `future` (a fresh edit after an undo discards the redone-away branch, standard undo/redo
 * semantics); UNDO/REDO move the present pointer across the two stacks without altering their
 * contents.
 *
 * Steps:
 * 1. LOAD_GRAPH replaces the present wholesale and resets both stacks - used only when swapping in
 *    an entirely different graph (e.g. loading the atlas sample), never as a disguised "mutate."
 * 2. UNDO/REDO are handled first and return early - they never themselves get pushed onto `past`.
 * 3. Every other action computes a new `present` via its own pure helper (addNode/updateNode/...
 *    below), then calls pushHistory to shift the stacks.
 */
export function graphHistoryReducer(state: HistoryState, action: GraphAction): HistoryState {
  switch (action.type) {
    case 'LOAD_GRAPH':
      return createInitialHistory(action.graph);

    case 'UNDO': {
      if (state.past.length === 0) {
        return state;
      }
      const previous = state.past[state.past.length - 1];
      return {
        past: state.past.slice(0, -1),
        present: previous,
        future: [state.present, ...state.future],
      };
    }

    case 'REDO': {
      if (state.future.length === 0) {
        return state;
      }
      const [next, ...rest] = state.future;
      return {
        past: [...state.past, state.present],
        present: next,
        future: rest,
      };
    }

    case 'APPLY_BATCH': {
      let graph = state.present;
      for (const subAction of action.actions) {
        graph = applyGraphEdit(graph, subAction);
      }
      return pushHistory(state, graph);
    }

    default:
      return pushHistory(state, applyGraphEdit(state.present, action));
  }
}

/** Shifts `present` into `past` and installs `newPresent`, clearing `future` - the one place every graph-mutating branch above funnels through. */
function pushHistory(state: HistoryState, newPresent: WorkflowGraph): HistoryState {
  if (newPresent === state.present) {
    return state;
  }
  return { past: [...state.past, state.present], present: newPresent, future: [] };
}

/**
 * Applies one non-undo/redo action to a graph, returning a new WorkflowGraph (never mutating the
 * input). Exported (added 2026-11-01) so aiWorkflowEditParser.ts can fold a proposed operations
 * batch over the live graph to check the RESULTING shape (e.g. reachability) before ever
 * dispatching it - the single source of truth for "what applying a GraphAction does," rather than
 * a second, parallel implementation of the same switch living in the parser.
 */
export function applyGraphEdit(graph: WorkflowGraph, action: Exclude<GraphAction, { type: 'LOAD_GRAPH' | 'UNDO' | 'REDO' | 'APPLY_BATCH' }>): WorkflowGraph {
  switch (action.type) {
    case 'ADD_NODE':
      return { ...graph, nodes: [...graph.nodes, action.node] };

    case 'ADD_NODE_WITH_EDGE':
      return { ...graph, nodes: [...graph.nodes, action.node], edges: [...graph.edges, action.edge] };

    case 'UPDATE_NODE_PROPERTIES':
      return {
        ...graph,
        nodes: graph.nodes.map((n) =>
          n.nodeId === action.nodeId
            ? { ...n, properties: { ...n.properties, ...action.properties }, displayName: action.displayName ?? n.displayName }
            : n,
        ),
      };

    case 'REMOVE_NODE':
      return {
        ...graph,
        nodes: graph.nodes.filter((n) => n.nodeId !== action.nodeId),
        edges: graph.edges.filter((e) => e.fromNodeId !== action.nodeId && e.toNodeId !== action.nodeId),
      };

    case 'ADD_EDGE':
      return { ...graph, edges: [...graph.edges, action.edge] };

    case 'UPDATE_EDGE_CONDITION':
      return {
        ...graph,
        edges: graph.edges.map((e) => (e.edgeId === action.edgeId ? { ...e, conditionType: action.conditionType } : e)),
      };

    case 'REMOVE_EDGE':
      return { ...graph, edges: graph.edges.filter((e) => e.edgeId !== action.edgeId) };

    case 'SET_START_NODE':
      return { ...graph, startNodeId: action.nodeId };

    default: {
      const exhaustiveCheck: never = action;
      return exhaustiveCheck;
    }
  }
}
