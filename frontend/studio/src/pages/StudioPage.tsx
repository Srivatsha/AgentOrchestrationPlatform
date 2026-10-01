// File: StudioPage.tsx
// Composes every Studio surface into one screen: the node palette, the graph canvas, the
// property/edge inspector, validation results, the simulation trace, and the publish toolbar. This
// is the one component wiring the real connector-catalog hook, the real GraphValidator/
// GraphSimulator, the undo/redo graph store, and the real HttpWorkflowPublishClient together - a
// deliberate "thin composition root" so every piece it wires remains independently unit-testable
// on its own (GraphValidator.golden.test.ts, graphHistoryReducer.test.ts, GraphSimulator.test.ts),
// while this file itself is exercised by StudioPage.integration.test.tsx via real user interaction.

import { useMemo, useState } from 'react';
import { issueDevToken } from '../api/devAuthClient';
import { HttpWorkflowPublishClient } from '../api/publishClient';
import { ATLAS_SAMPLE_GRAPH } from '../domain/__fixtures__/atlasSampleGraph';
import type { EdgeConditionType, WorkflowGraph } from '../domain/types';
import { GraphSimulator } from '../domain/simulation/GraphSimulator';
import type { SimulationResult } from '../domain/simulation/IGraphSimulator';
import { GraphValidator } from '../domain/validation/GraphValidator';
import { GraphCanvas } from '../components/Canvas/GraphCanvas';
import { EdgeInspector } from '../components/PropertyEditor/EdgeInspector';
import { NodePropertyEditor } from '../components/PropertyEditor/NodePropertyEditor';
import { NodePalette } from '../components/Palette/NodePalette';
import { SimulationPanel } from '../components/SimulationPanel/SimulationPanel';
import { StudioToolbar, type PublishUiState } from '../components/Toolbar/StudioToolbar';
import { ValidationPanel } from '../components/ValidationPanel/ValidationPanel';
import { useConnectorCatalog } from '../state/useConnectorCatalog';
import { useGraphStore } from '../state/useGraphStore';

/** A dev-placeholder author id, matching the same documented "no real IdP yet" stance the Gateway's own JwtOptions.cs carries - never a real authenticated user identity. Also doubles as the userId claim minted for the publish call's bearer token, matching useConnectorCatalog.ts's own dev identity so Studio mints exactly one kind of dev session, not two. */
const DEV_AUTHOR_ID = '00000000-0000-0000-0000-0000000000a1';

/** The dev-placeholder tenant id minted into the publish call's bearer token - identical to useConnectorCatalog.ts's own literal, since both are standing in for the same not-yet-real signed-in session. */
const DEV_TENANT_ID = '00000000-0000-0000-0000-0000000000a2';

/** The initial, trivially-valid graph a fresh Studio session starts from: a single, reachable terminal node, so validation starts at zero blocking issues rather than an immediately-broken empty canvas. */
const EMPTY_GRAPH: WorkflowGraph = {
  startNodeId: 'start',
  nodes: [{ nodeId: 'start', nodeType: 'terminal', displayName: 'Start / End', properties: {} }],
  edges: [],
};

/** Generates a node id guaranteed not to collide with any existing node, derived from its type id. */
function generateNodeId(existingIds: ReadonlySet<string>, typeId: string): string {
  const base = typeId.replace(/[^a-zA-Z0-9]/g, '_');
  let n = 1;
  let candidate = `${base}_${n}`;
  while (existingIds.has(candidate)) {
    n += 1;
    candidate = `${base}_${n}`;
  }
  return candidate;
}

const publishClient = new HttpWorkflowPublishClient();

/** The full Studio screen. */
export function StudioPage() {
  const catalog = useConnectorCatalog();
  const store = useGraphStore(EMPTY_GRAPH);

  const [selectedNodeId, setSelectedNodeId] = useState<string | null>(null);
  const [selectedEdgeId, setSelectedEdgeId] = useState<string | null>(null);
  const [connectMode, setConnectMode] = useState(false);
  const [pendingSourceNodeId, setPendingSourceNodeId] = useState<string | null>(null);
  const [simulationResult, setSimulationResult] = useState<SimulationResult | null>(null);
  const [publishState, setPublishState] = useState<PublishUiState>({ kind: 'idle' });
  const [workflowId, setWorkflowId] = useState('');

  const nodeTypes = catalog.status === 'loading' ? undefined : catalog.registry;

  const validator = useMemo(() => (nodeTypes ? new GraphValidator(nodeTypes) : null), [nodeTypes]);
  const simulator = useMemo(() => (nodeTypes ? new GraphSimulator(nodeTypes) : null), [nodeTypes]);

  const issues = useMemo(() => validator?.validate(store.graph) ?? [], [validator, store.graph]);
  const blockingIssues = useMemo(() => issues.filter((i) => i.severity === 'blocking'), [issues]);
  const nodeIdsWithBlockingIssues = useMemo(
    () => new Set(blockingIssues.map((i) => i.nodeId).filter((id): id is string => id !== undefined)),
    [blockingIssues],
  );

  const selectedNode = store.graph.nodes.find((n) => n.nodeId === selectedNodeId) ?? null;
  const selectedEdge = store.graph.edges.find((e) => e.edgeId === selectedEdgeId) ?? null;

  /** Handles a node click: in connect mode, the first click picks the source and the second completes the edge; otherwise it just selects the node for editing. */
  function handleSelectNode(nodeId: string): void {
    if (!connectMode) {
      setSelectedNodeId(nodeId);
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

    const existingEdgeIds = new Set(store.graph.edges.map((e) => e.edgeId));
    let n = 1;
    let edgeId = `e-${pendingSourceNodeId}-${nodeId}-${n}`;
    while (existingEdgeIds.has(edgeId)) {
      n += 1;
      edgeId = `e-${pendingSourceNodeId}-${nodeId}-${n}`;
    }

    store.dispatch({ type: 'ADD_EDGE', edge: { edgeId, fromNodeId: pendingSourceNodeId, toNodeId: nodeId, conditionType: 'Always' } });
    setPendingSourceNodeId(null);
  }

  /** Selects an edge for the EdgeInspector, clearing any node selection (the two inspectors are mutually exclusive). */
  function handleSelectEdge(edgeId: string): void {
    setSelectedEdgeId(edgeId);
    setSelectedNodeId(null);
  }

  /** Adds a new node of the given registered type at a freshly generated, collision-free id, then selects it for immediate editing. */
  function handleAddNode(typeId: string): void {
    const existingIds = new Set(store.graph.nodes.map((n) => n.nodeId));
    const nodeId = generateNodeId(existingIds, typeId);
    const definition = nodeTypes?.get(typeId);
    store.dispatch({
      type: 'ADD_NODE',
      node: { nodeId, nodeType: typeId, displayName: definition?.displayName ?? typeId, properties: {} },
    });
    setSelectedNodeId(nodeId);
    setSelectedEdgeId(null);
  }

  /** Replaces the current graph document wholesale with the real atlas §02 / WorkflowReplayTests fixture, resetting selection, any prior simulation trace, and any prior publish result. */
  function handleLoadSample(): void {
    store.dispatch({ type: 'LOAD_GRAPH', graph: ATLAS_SAMPLE_GRAPH });
    setSelectedNodeId(null);
    setSelectedEdgeId(null);
    setSimulationResult(null);
    setPublishState({ kind: 'idle' });
  }

  /** Runs the real GraphSimulator dry run against the current graph document and stores its trace for SimulationPanel. */
  function handleRunSimulation(): void {
    if (!simulator) return;
    setSimulationResult(simulator.run(store.graph));
  }

  /**
   * Submits the current graph document as a new draft version via the real HttpWorkflowPublishClient.
   *
   * Steps:
   * 1. Require a non-empty workflow id (Studio has no "create workflow" flow of its own - the id
   *    must already exist in the Registry for this call to succeed).
   * 2. Mint a dev-only bearer token (same dev-auth issuer and identity shape useConnectorCatalog.ts
   *    uses) - the save-draft endpoint sits behind UseTenantResolution(), whose
   *    ClaimBasedTenantResolutionStrategy needs a tenant_id claim to resolve a tenant at all.
   * 3. Call IWorkflowPublishClient.saveDraft with that token and map its three real outcomes to the
   *    toolbar's own PublishUiState, never leaving the UI in a silent/ambiguous "publishing
   *    forever" state.
   * 4. Catch any unexpected network/parse failure and surface it the same way, rather than letting
   *    it escape as an unhandled promise rejection.
   */
  async function handlePublish(): Promise<void> {
    if (!workflowId.trim()) {
      setPublishState({ kind: 'failed', message: 'Enter a workflow id to publish to.' });
      return;
    }
    setPublishState({ kind: 'publishing' });
    try {
      const session = await issueDevToken(DEV_AUTHOR_ID, DEV_TENANT_ID, 'Operator');
      const result = await publishClient.saveDraft(workflowId.trim(), store.graph, DEV_AUTHOR_ID, session.accessToken);
      if (result.kind === 'saved') {
        setPublishState({ kind: 'succeeded', workflowVersionId: result.workflowVersionId });
      } else if (result.kind === 'workflow-not-found') {
        setPublishState({ kind: 'failed', message: `Workflow "${workflowId}" was not found for this tenant.` });
      } else {
        setPublishState({ kind: 'failed', message: result.error });
      }
    } catch (err) {
      setPublishState({ kind: 'failed', message: err instanceof Error ? err.message : 'Unknown error.' });
    }
  }

  return (
    <div className="flex flex-col h-screen">
      <StudioToolbar
        canUndo={store.canUndo}
        canRedo={store.canRedo}
        onUndo={store.undo}
        onRedo={store.redo}
        connectMode={connectMode}
        onToggleConnectMode={() => {
          setConnectMode((v) => !v);
          setPendingSourceNodeId(null);
        }}
        blockingIssueCount={blockingIssues.length}
        onPublish={() => void handlePublish()}
        publishState={publishState}
        onLoadSample={handleLoadSample}
      />

      <div className="flex items-center gap-2 px-2 py-1 border-b border-line bg-surface-2">
        <label htmlFor="workflow-id" className="text-xs text-ink-soft">
          Workflow id
        </label>
        <input
          id="workflow-id"
          type="text"
          value={workflowId}
          onChange={(e) => setWorkflowId(e.target.value)}
          placeholder="00000000-0000-0000-0000-000000000000"
          className="border border-border rounded-sm px-2 py-0.5 text-xs bg-surface text-ink w-80"
        />
      </div>

      <div className="flex flex-1 min-h-0">
        <div className="w-56 flex-shrink-0">
          <NodePalette
            nodeTypes={nodeTypes ?? new Map()}
            onAddNode={handleAddNode}
            catalogStatus={catalog.status}
            catalogErrorMessage={catalog.status === 'error' ? catalog.message : undefined}
          />
        </div>

        <div className="flex-1 min-w-0 overflow-auto">
          <GraphCanvas
            graph={store.graph}
            nodeTypes={nodeTypes ?? new Map()}
            selectedNodeId={selectedNodeId}
            selectedEdgeId={selectedEdgeId}
            nodeIdsWithBlockingIssues={nodeIdsWithBlockingIssues}
            onSelectNode={handleSelectNode}
            onSelectEdge={handleSelectEdge}
          />
        </div>

        <div className="w-80 flex-shrink-0 border-l border-line bg-surface-2 overflow-y-auto flex flex-col">
          {selectedNode && (
            <NodePropertyEditor
              node={selectedNode}
              definition={nodeTypes?.get(selectedNode.nodeType)}
              isStart={selectedNode.nodeId === store.graph.startNodeId}
              onPropertyChange={(key, value) =>
                store.dispatch({ type: 'UPDATE_NODE_PROPERTIES', nodeId: selectedNode.nodeId, properties: { [key]: value } })
              }
              onDisplayNameChange={(value) =>
                store.dispatch({ type: 'UPDATE_NODE_PROPERTIES', nodeId: selectedNode.nodeId, properties: {}, displayName: value })
              }
              onSetAsStart={() => store.dispatch({ type: 'SET_START_NODE', nodeId: selectedNode.nodeId })}
              onDelete={() => {
                store.dispatch({ type: 'REMOVE_NODE', nodeId: selectedNode.nodeId });
                setSelectedNodeId(null);
              }}
            />
          )}
          {selectedEdge && (
            <EdgeInspector
              edge={selectedEdge}
              onConditionChange={(conditionType: EdgeConditionType) =>
                store.dispatch({ type: 'UPDATE_EDGE_CONDITION', edgeId: selectedEdge.edgeId, conditionType })
              }
              onDelete={() => {
                store.dispatch({ type: 'REMOVE_EDGE', edgeId: selectedEdge.edgeId });
                setSelectedEdgeId(null);
              }}
            />
          )}

          <ValidationPanel issues={issues} onIssueClick={(issue) => issue.nodeId && setSelectedNodeId(issue.nodeId)} />
          <SimulationPanel result={simulationResult} onRun={handleRunSimulation} />
        </div>
      </div>
    </div>
  );
}
