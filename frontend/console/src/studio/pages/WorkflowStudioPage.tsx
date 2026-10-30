// File: WorkflowStudioPage.tsx
// Agent Studio, merged into Console as "Workflow Studio" (2026-10-30), per the user's own layout
// spec: a VS-Code-style three-pane screen -
//   left  - the orchestration platform's own Projects nav, for context on which project this
//           workflow is being edited in;
//   center - the entire workflow graph (StudioToolbar + GraphCanvas, BPMN-style node cards);
//   right - an AI-assisted chat window for editing the workflow (WorkflowStudioChatPanel), with
//           the node property/edge/validation/simulation inspectors collapsed into a drawer above
//           it rather than a fourth persistent column, so the chat stays the dominant view.
//
// Composes the same real pieces frontend/studio's own StudioPage.tsx did (GraphValidator/
// GraphSimulator, the undo/redo graph store, the real HttpWorkflowPublishClient, the real
// connector-catalog hook) - see this file's own inline comments for what changed in the port vs.
// frontend/studio's original (publish's auth adaptation, the layout restructure, the new chat
// panel).
//
// Updated 2026-10-30 (flat project scoping): registry.WorkflowDefinitions.ProjectId is now real,
// read and written end to end (see workflowDefinitionClient.ts and the Registry's own
// WorkflowDefinitionEndpoints.cs), so the left pane's project selection is no longer decorative -
// it reads/writes the app-wide SelectedProjectContext (the same selection the AppShell's top-right
// dropdown and a Project's own Workflows tab use), and an incoming `?workflowId=` query param
// (set by that Workflows tab's "Open in Studio" action) prefills the workflow id automatically.

import { useEffect, useMemo, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useProjects } from '../../hooks/useProjects';
import { useSelectedProject } from '../../projects/ProjectContext';
import { IconPlus, IconSparkles } from '../../components/icons';
import { Dialog } from '../../components/Dialog';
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
import { WorkflowStudioChatPanel } from '../components/ChatPanel/WorkflowStudioChatPanel';
import { useConnectorCatalog } from '../state/useConnectorCatalog';
import { useGraphStore } from '../state/useGraphStore';
import { HttpWorkflowPublishClient } from '../api/publishClient';
import { HttpWorkflowStudioChatClient } from '../api/workflowStudioChatClient';
import { useAuth } from '../../auth/AuthContext';

/** `localStorage` key for the device-local "recently opened workflow id" list - a client-side convenience, never server data (see this file's own header for why no real list endpoint exists yet). */
const RECENT_WORKFLOW_IDS_KEY = 'workflow-studio-recent-ids';
const MAX_RECENT_WORKFLOW_IDS = 8;

/** The initial, trivially-valid graph a fresh Studio session starts from: a single, reachable terminal node. */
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

/** Reads the device-local recent-workflow-id list, newest first. Never throws on malformed/absent storage. */
function readRecentWorkflowIds(): string[] {
  try {
    const raw = window.localStorage.getItem(RECENT_WORKFLOW_IDS_KEY);
    const parsed = raw ? (JSON.parse(raw) as unknown) : [];
    return Array.isArray(parsed) ? parsed.filter((v): v is string => typeof v === 'string') : [];
  } catch {
    return [];
  }
}

/** Records `workflowId` as most-recently-opened, capped at `MAX_RECENT_WORKFLOW_IDS`. */
function recordRecentWorkflowId(workflowId: string): string[] {
  const existing = readRecentWorkflowIds().filter((id) => id !== workflowId);
  const next = [workflowId, ...existing].slice(0, MAX_RECENT_WORKFLOW_IDS);
  try {
    window.localStorage.setItem(RECENT_WORKFLOW_IDS_KEY, JSON.stringify(next));
  } catch {
    // Best-effort only - a full/blocked localStorage must never break authoring.
  }
  return next;
}

const publishClient = new HttpWorkflowPublishClient();
const chatClient = new HttpWorkflowStudioChatClient();

/** The full Workflow Studio screen: left nav, center canvas, right AI chat. */
export function WorkflowStudioPage() {
  const { session } = useAuth();
  const { projects, isLoading: projectsLoading } = useProjects();
  const { selectedProjectId, setSelectedProjectId } = useSelectedProject();
  const [searchParams] = useSearchParams();
  const catalog = useConnectorCatalog();
  const store = useGraphStore(EMPTY_GRAPH);

  const [workflowId, setWorkflowId] = useState(() => searchParams.get('workflowId') ?? '');
  const [recentWorkflowIds, setRecentWorkflowIds] = useState<string[]>(() => readRecentWorkflowIds());

  // A workflow opened from a Project's "Workflows" tab arrives as ?workflowId= - prefill and
  // record it the same way opening one from the recent-id list does. Only reacts to the URL
  // param changing (e.g. navigating here again with a different id), never overwrites an id the
  // author has since typed over by hand.
  useEffect(() => {
    const fromUrl = searchParams.get('workflowId');
    if (fromUrl) {
      setWorkflowId(fromUrl);
      setRecentWorkflowIds(recordRecentWorkflowId(fromUrl));
    }
  }, [searchParams]);

  const [selectedNodeId, setSelectedNodeId] = useState<string | null>(null);
  const [selectedEdgeId, setSelectedEdgeId] = useState<string | null>(null);
  const [connectMode, setConnectMode] = useState(false);
  const [pendingSourceNodeId, setPendingSourceNodeId] = useState<string | null>(null);
  const [simulationResult, setSimulationResult] = useState<SimulationResult | null>(null);
  const [publishState, setPublishState] = useState<PublishUiState>({ kind: 'idle' });
  const [isPaletteOpen, setIsPaletteOpen] = useState(false);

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
  const graphJson = useMemo(() => JSON.stringify(store.graph), [store.graph]);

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

  /** Adds a new node of the given registered type at a freshly generated, collision-free id, then selects it for immediate editing and closes the add-node popover. */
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
    setIsPaletteOpen(false);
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

  /** Opens a workflow id for editing, recording it in the device-local recent list. Does not fetch anything server-side yet - there is no "load existing draft" endpoint, only save-draft (see this file's own header). */
  function handleOpenWorkflowId(id: string): void {
    setWorkflowId(id);
    setRecentWorkflowIds(recordRecentWorkflowId(id));
  }

  /**
   * Submits the current graph document as a new draft version via the real HttpWorkflowPublishClient.
   *
   * Steps:
   * 1. Require a non-empty workflow id (Studio has no "create workflow" flow of its own - the id
   *    must already exist in the Registry for this call to succeed).
   * 2. Call IWorkflowPublishClient.saveDraft under the real signed-in session's own user id (no
   *    dev token is minted - see publishClient.ts's own header for why).
   * 3. Map its three real outcomes to the toolbar's own PublishUiState, record the id as recently
   *    opened on success, never leaving the UI in a silent/ambiguous "publishing forever" state.
   */
  async function handlePublish(): Promise<void> {
    if (!workflowId.trim()) {
      setPublishState({ kind: 'failed', message: 'Enter a workflow id to publish to.' });
      return;
    }
    setPublishState({ kind: 'publishing' });
    try {
      const authorId = session?.userId ?? '';
      const result = await publishClient.saveDraft(workflowId.trim(), store.graph, authorId);
      if (result.kind === 'saved') {
        setPublishState({ kind: 'succeeded', workflowVersionId: result.workflowVersionId });
        setRecentWorkflowIds(recordRecentWorkflowId(workflowId.trim()));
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
    <div className="flex h-full -m-6">
      {/* Left pane: the orchestration platform's own Projects nav, for context on this workflow. */}
      <aside className="w-60 flex-shrink-0 border-r border-line bg-surface-2 overflow-y-auto flex flex-col">
        <div className="p-3 border-b border-line">
          <h2 className="text-xs uppercase tracking-wide text-ink-soft font-semibold">Projects</h2>
        </div>
        <div className="flex-1 overflow-y-auto p-2 flex flex-col gap-1">
          {projectsLoading && <p className="text-xs text-ink-soft px-2">Loading…</p>}
          {!projectsLoading && projects.length === 0 && <p className="text-xs text-ink-soft px-2">No projects yet.</p>}
          {projects.map((project) => (
            <button
              key={project.projectId}
              type="button"
              onClick={() => setSelectedProjectId(project.projectId)}
              className={`text-left text-sm px-2.5 py-1.5 rounded-sm ${
                selectedProjectId === project.projectId ? 'bg-accent-tint text-accent font-medium' : 'text-ink hover:bg-surface'
              }`}
            >
              {project.name}
            </button>
          ))}
        </div>

        <div className="p-3 border-t border-line">
          <h2 className="text-xs uppercase tracking-wide text-ink-soft font-semibold mb-2">Workflow</h2>
          <input
            type="text"
            value={workflowId}
            onChange={(e) => setWorkflowId(e.target.value)}
            placeholder="00000000-0000-0000-0000-000000000000"
            className="field-input w-full text-xs mb-2"
          />
          {recentWorkflowIds.length > 0 && (
            <div className="flex flex-col gap-1">
              <span className="text-[11px] text-ink-muted">Recently opened on this device</span>
              {recentWorkflowIds.map((id) => (
                <button
                  key={id}
                  type="button"
                  onClick={() => handleOpenWorkflowId(id)}
                  className="text-left text-[11px] font-mono text-ink-soft hover:text-accent truncate"
                  title={id}
                >
                  {id}
                </button>
              ))}
            </div>
          )}
          <p className="text-[11px] text-ink-muted mt-2">
            Selecting a project here also updates the project dropdown in the top bar. New workflows are usually
            opened from a project's own Workflows tab; this field is for opening one directly by id.
          </p>
        </div>
      </aside>

      {/* Center pane: the entire workflow canvas. */}
      <div className="flex-1 min-w-0 flex flex-col">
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

        <div className="flex items-center gap-2 px-2 py-1.5 border-b border-line bg-surface-2">
          <button
            type="button"
            onClick={() => setIsPaletteOpen(true)}
            className="btn-secondary px-2.5 py-1 text-xs flex items-center gap-1.5"
          >
            <IconPlus size={14} /> Add node
          </button>
        </div>

        <div className="flex-1 min-h-0 overflow-auto">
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
      </div>

      {/* Right pane: inspectors (only when something needs attention) above the AI chat. */}
      <aside className="w-96 flex-shrink-0 border-l border-line bg-surface flex flex-col">
        {(selectedNode || selectedEdge || blockingIssues.length > 0 || simulationResult) && (
          <div className="max-h-[45%] overflow-y-auto border-b border-line bg-surface-2 flex flex-col">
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
        )}

        <div className="flex-1 min-h-0">
          <WorkflowStudioChatPanel client={chatClient} graphJson={graphJson} />
        </div>
      </aside>

      {isPaletteOpen && (
        <Dialog title="Add a node" onClose={() => setIsPaletteOpen(false)}>
          <div className="flex items-center gap-2 mb-3 text-sm text-ink-soft">
            <IconSparkles size={14} /> Or ask the AI assistant to suggest one.
          </div>
          <NodePalette
            nodeTypes={nodeTypes ?? new Map()}
            onAddNode={handleAddNode}
            catalogStatus={catalog.status}
            catalogErrorMessage={catalog.status === 'error' ? catalog.message : undefined}
          />
        </Dialog>
      )}
    </div>
  );
}
