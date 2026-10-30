// File: useGraphStore.ts
// Thin React binding over the pure graphHistoryReducer - the only place this module touches React
// at all, per the same "pure core, thin framework shell" split the reducer's own file header
// explains. Every component in this app reads/mutates the graph exclusively through the actions
// this hook returns, never by reaching into React state shaped around DOM nodes.

import { useCallback, useMemo, useReducer } from 'react';
import type { WorkflowGraph } from '../domain/types';
import { createInitialHistory, graphHistoryReducer, type GraphAction } from './graphHistoryReducer';

/** The graph document plus undo/redo controls and mutation actions - everything a canvas/toolbar/editor needs. */
export interface GraphStore {
  readonly graph: WorkflowGraph;
  readonly canUndo: boolean;
  readonly canRedo: boolean;
  readonly dispatch: (action: GraphAction) => void;
  readonly undo: () => void;
  readonly redo: () => void;
}

/** React hook wrapping {@link graphHistoryReducer} for one Studio session's graph document. */
export function useGraphStore(initialGraph: WorkflowGraph): GraphStore {
  const [state, dispatch] = useReducer(graphHistoryReducer, initialGraph, createInitialHistory);

  const undo = useCallback(() => dispatch({ type: 'UNDO' }), []);
  const redo = useCallback(() => dispatch({ type: 'REDO' }), []);

  return useMemo(
    () => ({
      graph: state.present,
      canUndo: state.past.length > 0,
      canRedo: state.future.length > 0,
      dispatch,
      undo,
      redo,
    }),
    [state, undo, redo],
  );
}
