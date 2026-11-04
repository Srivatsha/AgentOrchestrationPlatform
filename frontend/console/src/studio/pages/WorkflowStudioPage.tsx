// File: WorkflowStudioPage.tsx
// Agent Studio, merged into Console as "Workflow Studio" (2026-10-30), per the user's own layout
// spec: a VS-Code-style screen -
//   left  - a read-only browser of the selected project's own Workflows/Assets/Queues
//           (StudioResourcesPanel), replacing the original Projects-nav left pane;
//   center - the entire workflow graph (StudioToolbar + GraphCanvas, BPMN-style node cards);
//   right - an AI-assisted chat window for editing the workflow (WorkflowStudioChatPanel), with
//           the node property/edge/validation/simulation inspectors collapsed into a drawer above
//           it rather than a fourth persistent column, so the chat stays the dominant view.
//
// Updated 2026-10-30 (Workflow Studio UX pass), per the user's own four-part feedback:
// 1. "Remove the inner left pane, since project selection is available on top" - the old Projects
//    list + raw workflow-id text box are gone. Project selection lives solely in the shared
//    SelectedProjectContext (the AppShell's top-right dropdown); workflow selection now happens by
//    clicking a workflow in the new left StudioResourcesPanel, or via an incoming `?workflowId=`
//    query param (set by a Project's "Workflows" tab).
// 2. "Not user friendly node generation... seamless like Flowable" - replaced the old "open a
//    Dialog, pick a type, then separately toggle Connect mode and click two nodes" flow with a
//    single-click inline popover per node (AddNextNodeMenu.tsx, NodeShape.tsx's own "+" trigger)
//    that creates the node AND its connecting edge in one atomic action (ADD_NODE_WITH_EDGE), with
//    a real CSS mount animation on the new node/edge (index.css's studio-node-enter/edge-enter).
//    The old modal palette ("+ Add node" below) stays, for the different case of an intentionally
//    disconnected node to wire up later.
// 3. "After workflow is generated, show a small snippet of the yaml or json" - StudioToolbar's new
//    "View config" toggle opens WorkflowConfigDrawer, the real JSON wire shape.
// 4. "All Project resources should be available in studio during design, assets, queues etc" -
//    StudioResourcesPanel's Assets/Queues tabs.
//
// Also newly real: opening a workflow (from the URL param or the resources panel) now actually
// loads its last-saved draft graph via the new GET .../versions/draft endpoint
// (workflowDefinitionClient.ts's own header explains why this previously did not exist at all -
// SaveDraftAsync was write-only).

import { useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useSelectedProject } from '../../projects/ProjectContext';
import { IconPlus, IconSparkles } from '../../components/icons';
import { Dialog } from '../../components/Dialog';
import { ATLAS_SAMPLE_GRAPH } from '../domain/__fixtures__/atlasSampleGraph';
import type { EdgeConditionType, WorkflowGraph } from '../domain/types';
import { GraphSimulator } from '../domain/simulation/GraphSimulator';
import type { SimulationResult } from '../domain/simulation/IGraphSimulator';
import { GraphValidator } from '../domain/validation/GraphValidator';
import { GraphCanvas } from '../components/Canvas/GraphCanvas';
import { CanvasMinimap } from '../components/Canvas/CanvasMinimap';
import { CanvasTools } from '../components/Canvas/CanvasTools';
import type { LayoutDirection } from '../components/Canvas/layout';
import { WorkflowConfigDrawer } from '../components/ConfigDrawer/WorkflowConfigDrawer';
import { StudioCollaborationDrawer, type CollaborationTab } from '../components/Comments/StudioCollaborationDrawer';
import { TemplateGalleryDialog } from '../components/Templates/TemplateGalleryDialog';
import { HttpCollaborationClient } from '../api/collaborationClient';
import { buildReplaceGraphActions, isEmptyGraph } from '../domain/templates/replaceGraph';
import type { WorkflowTemplate } from '../domain/templates/workflowTemplates';
import { EdgeInspector } from '../components/PropertyEditor/EdgeInspector';
import { BoundNodePropertyEditor } from '../components/PropertyEditor/BoundNodePropertyEditor';
import { NodePalette } from '../components/Palette/NodePalette';
import { StudioResourcesPanel } from '../components/ResourcesPanel/StudioResourcesPanel';
import { SimulationPanel } from '../components/SimulationPanel/SimulationPanel';
import { StudioToolbar, type AutosaveStatus, type PublishUiState } from '../components/Toolbar/StudioToolbar';
import { ValidationPanel } from '../components/ValidationPanel/ValidationPanel';
import { WorkflowStudioChatPanel } from '../components/ChatPanel/WorkflowStudioChatPanel';
import { useConnectorCatalog } from '../state/useConnectorCatalog';
import { useCanvasController } from '../state/useCanvasController';
import { useCanvasLayout } from '../state/useCanvasLayout';
import { useGraphStore } from '../state/useGraphStore';
import { useWorkflowName } from '../state/useWorkflowName';
import type { GraphAction } from '../state/graphHistoryReducer';
import { ApiError } from '../../api/errors';
import { HttpWorkflowPublishClient } from '../api/publishClient';
import { HttpVersionsClient, type VersionDetail } from '../api/versionsClient';
import { HttpPromotionClient } from '../api/promotionClient';
import { ConflictBanner } from '../components/Versions/ConflictBanner';
import { StudioVersionsDrawer, type VersionsDrawerTab } from '../components/Versions/StudioVersionsDrawer';
import { HttpWorkflowStudioChatClient } from '../api/workflowStudioChatClient';
import { useAuth } from '../../auth/AuthContext';
import { HttpRunsClient } from '../api/runsClient';
import { HttpTriggersClient } from '../api/triggersClient';
import { RunPanel } from '../components/Runs/RunPanel';
import { TriggersPanel } from '../components/Triggers/TriggersPanel';
import { nodeVisuals } from '../domain/runs/runView';
import { useRunSession } from '../state/useRunSession';
import { overlayVisibility, useElementHeight } from '../state/useElementHeight';

/** How long to wait after the last graph change before autosaving - long enough that a burst of
 * edits (e.g. an AI-applied batch immediately followed by a property tweak) coalesces into one
 * save, short enough that closing the tab a few seconds later still has a real draft behind it. */
const AUTOSAVE_DEBOUNCE_MS = 1500;

/** Zoom bounds and step - added 2026-11-01 per the user's own request ("how can we zoom in and
 * out"). 40% to 200%, in 10-point steps, which keeps every step readable without overshooting into
 * unusably tiny/huge territory. Moved here from GraphCanvas.tsx (2026-11-01, zoom-bar pinning fix)
 * - see this file's own `zoom` state declaration below for why the state itself lives here now. */
const MIN_ZOOM = 0.4;
const MAX_ZOOM = 2;
const ZOOM_STEP = 0.1;
const DEFAULT_ZOOM = 1;

/**
 * Added 2026-11-01: the exact subset of GraphValidator's own 'blocking' issue codes that mirror
 * what the real Workflow Registry's own WorkflowGraphDocument constructor rejects at save time -
 * confirmed by reading that type's own doc comment and code (empty graph, bad start node id, a
 * dangling edge, or a node unreachable from start - structural soundness only). Every OTHER
 * blocking code (a missing required property, a decision with no outgoing edge, etc.) is a
 * node-type-schema completeness concern the Registry doesn't even model - it stores an opaque
 * graph document and only validates structure, never a specific node type's property schema.
 *
 * This distinction is why autosave is gated on THIS narrower set rather than on blockingIssueCount
 * as a whole the way the explicit Publish button is: gating on every blocking issue would mean
 * autosave almost never fires during ordinary mid-authoring (a freshly added node is blocking -
 * MISSING_REQUIRED_PROPERTY - until its fields are filled in, which is precisely the in-progress
 * state a draft is supposed to tolerate), while never gating at all means autosave attempts a save
 * the Registry will hard-reject with a 422 - discovered live by Playwright-verifying this feature
 * against a deliberately disconnected node (Studio's own "Add disconnected node" flow, an
 * intentionally-supported mid-authoring state).
 */
const STRUCTURAL_VALIDATION_CODES: ReadonlySet<string> = new Set(['NO_START_NODE', 'DANGLING_EDGE', 'UNREACHABLE_NODE']);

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

const publishClient = new HttpWorkflowPublishClient();
const chatClient = new HttpWorkflowStudioChatClient();
const versionsClient = new HttpVersionsClient();
const promotionClient = new HttpPromotionClient();
const collaborationClient = new HttpCollaborationClient();
const runsClient = new HttpRunsClient();
const triggersClient = new HttpTriggersClient();

/** The full Workflow Studio screen: left resources pane, center canvas, right AI chat. */
export function WorkflowStudioPage() {
  const { session } = useAuth();
  const { selectedProjectId } = useSelectedProject();
  const [searchParams] = useSearchParams();
  const navigate = useNavigate();
  const catalog = useConnectorCatalog();
  const store = useGraphStore(EMPTY_GRAPH);

  const [workflowId, setWorkflowId] = useState(() => searchParams.get('workflowId') ?? '');
  const [draftLoading, setDraftLoading] = useState(false);
  const [draftError, setDraftError] = useState<string | null>(null);
  // Added 2026-11-01, per the user's own request to show the open workflow's real name instead of
  // its raw GUID near the toolbar - see useWorkflowName.ts's own header for the resolution order.
  const workflowName = useWorkflowName(workflowId, selectedProjectId);

  // Node/edge selection (incl. multi-select), Connect-mode clicks, shortcuts, fit and search live in
  // useCanvasController - called below, once the graph store and layout exist.
  const [connectMode, setConnectMode] = useState(false);
  const [pendingSourceNodeId, setPendingSourceNodeId] = useState<string | null>(null);
  const [simulationResult, setSimulationResult] = useState<SimulationResult | null>(null);
  const [publishState, setPublishState] = useState<PublishUiState>({ kind: 'idle' });
  const [autosaveStatus, setAutosaveStatus] = useState<AutosaveStatus>({ kind: 'idle' });
  const [isPaletteOpen, setIsPaletteOpen] = useState(false);
  const [configDrawerOpen, setConfigDrawerOpen] = useState(false);
  // Studio feature pass: comments/activity drawer, template gallery, open-thread count for the toolbar.
  const [collaborationTab, setCollaborationTab] = useState<CollaborationTab | null>(null);
  const [openCommentThreads, setOpenCommentThreads] = useState(0);
  const [templatesOpen, setTemplatesOpen] = useState(false);
  // Workflows whose gallery the author already dismissed this session, so it is not re-shown on every render.
  const galleryDismissedRef = useRef<Set<string>>(new Set());
  // Added 2026-11-01, per the user's own request ("is it possible to [have] vertical flows") - a
  // pure canvas rendering preference, not part of the saved graph document (see layout.ts's own
  // LayoutDirection doc comment), so it intentionally resets to the default on reload rather than
  // persisting - exactly like zoom.
  const [layoutDirection, setLayoutDirection] = useState<LayoutDirection>('horizontal');

  // The canvas's own zoom level - moved here from GraphCanvas.tsx (2026-11-01, fixing a real
  // reported bug: the zoom control bar used to live inside GraphCanvas's own wrapper div, a CHILD
  // of this page's `overflow-auto` scroll container below, so the bar scrolled away with the
  // zoomed content instead of staying pinned to the visible corner). Now the bar renders here, as
  // GraphCanvas's own SIBLING inside that same scroll container (made `relative` below) so it's
  // pinned to the real, non-scrolling viewport box - GraphCanvas itself only ever receives the
  // current zoom VALUE as a prop. A pure view preference, not part of the saved graph document,
  // exactly like layoutDirection above.
  const [zoom, setZoom] = useState(DEFAULT_ZOOM);
  const zoomIn = () => setZoom((z) => Math.min(MAX_ZOOM, Math.round((z + ZOOM_STEP) * 100) / 100));
  const zoomOut = () => setZoom((z) => Math.max(MIN_ZOOM, Math.round((z - ZOOM_STEP) * 100) / 100));
  const resetZoom = () => setZoom(DEFAULT_ZOOM);

  // Tracks the JSON of whatever was last successfully saved (by either an explicit Publish click
  // or the autosave loop below), so a graph that hasn't actually changed since then - most notably
  // right after loading a workflow's own just-saved draft - never triggers a redundant save. A ref,
  // not state: reading/writing it must never itself cause a render.
  const lastSavedGraphJsonRef = useRef<string | null>(null);
  // Serializes every real save (explicit or auto) through one flag, so an autosave firing mid-way
  // through an explicit Publish (or vice versa) waits rather than racing it into two concurrent
  // POSTs for the same workflow.
  const isSavingRef = useRef(false);
  // Optimistic concurrency: the id of the version this editor loaded or last saved. Sent with every
  // save; the Registry answers 409 if a newer version exists (someone else saved). A ref because the
  // async save paths read it at call time and it must never itself cause a render.
  const baseVersionIdRef = useRef<string | null>(null);
  // Set when the Registry refused a save with 409. While non-null, autosave is paused and the
  // ConflictBanner asks the author to choose; nothing is resolved automatically.
  const [conflict, setConflict] = useState<{ message: string } | null>(null);
  const [conflictBusy, setConflictBusy] = useState(false);
  const [conflictResolveError, setConflictResolveError] = useState<string | null>(null);
  // Versions / Promote drawer (null = closed), and a key that changes after each successful save so
  // the open drawer refreshes its lists.
  const [versionsDrawerTab, setVersionsDrawerTab] = useState<VersionsDrawerTab | null>(null);
  const [versionsRefreshKey, setVersionsRefreshKey] = useState<string | null>(null);
  // Run / Triggers drawers ("run from Studio"). Like the versions drawer they share the bottom of the
  // center column, so opening one closes the others (see the toolbar wiring below) - three stacked
  // drawers would leave the canvas no room.
  const [runDrawerOpen, setRunDrawerOpen] = useState(false);
  const [triggersOpen, setTriggersOpen] = useState(false);
  const [runSession, runControls] = useRunSession(runsClient, workflowId.trim());
  const runVisuals = useMemo(() => nodeVisuals(runSession.timeline), [runSession.timeline]);
  // Floating canvas chrome (minimap, tools strip) is dropped when a drawer leaves the canvas short.
  const canvasViewportRef = useRef<HTMLDivElement>(null);
  const overlays = overlayVisibility(useElementHeight(canvasViewportRef));

  const nodeTypes = catalog.status === 'loading' ? undefined : catalog.registry;

  // currentWorkflowId lets the workflow.call node type reject a self-call while authoring, rather
  // than only at runtime (where the Agent Runner also refuses it).
  const validator = useMemo(
    () => (nodeTypes ? new GraphValidator(nodeTypes, { currentWorkflowId: workflowId || undefined }) : null),
    [nodeTypes, workflowId],
  );
  const simulator = useMemo(() => (nodeTypes ? new GraphSimulator(nodeTypes) : null), [nodeTypes]);

  const issues = useMemo(() => validator?.validate(store.graph) ?? [], [validator, store.graph]);
  const blockingIssues = useMemo(() => issues.filter((i) => i.severity === 'blocking'), [issues]);
  const nodeIdsWithBlockingIssues = useMemo(
    () => new Set(blockingIssues.map((i) => i.nodeId).filter((id): id is string => id !== undefined)),
    [blockingIssues],
  );
  // See STRUCTURAL_VALIDATION_CODES's own doc comment for why autosave is gated on this narrower
  // set rather than on blockingIssues as a whole.
  const hasStructuralBlockingIssue = useMemo(
    () => blockingIssues.some((i) => STRUCTURAL_VALIDATION_CODES.has(i.code)),
    [blockingIssues],
  );

  // Canvas positions (auto layout + hand-placed, persisted per workflow) and interaction wiring.
  // Positions are deliberately NOT part of the graph/undo history or the versioned registry
  // document - see useCanvasLayout.ts.
  const canvasScrollRef = useRef<HTMLDivElement>(null);
  const canvasSearchInputRef = useRef<HTMLInputElement>(null);
  const canvasLayout = useCanvasLayout({
    graph: store.graph,
    direction: layoutDirection,
    workflowId,
    graphReady: !draftLoading,
    onAdoptDirection: setLayoutDirection,
  });
  const {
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
  } = useCanvasController({
    graph: store.graph,
    dispatch: store.dispatch,
    undo: store.undo,
    redo: store.redo,
    layout: canvasLayout,
    zoom,
    setZoom,
    minZoom: MIN_ZOOM,
    connectMode,
    pendingSourceNodeId,
    setPendingSourceNodeId,
    scrollRef: canvasScrollRef,
    searchInputRef: canvasSearchInputRef,
  });

  const selectedNode = store.graph.nodes.find((n) => n.nodeId === selectedNodeId) ?? null;
  const selectedEdge = store.graph.edges.find((e) => e.edgeId === selectedEdgeId) ?? null;
  const graphJson = useMemo(() => JSON.stringify(store.graph), [store.graph]);

  /** Opens a different workflow: updates the URL (so a refresh keeps it) and lets the effect below
   * load its real saved draft. */
  function handleOpenWorkflow(id: string): void {
    navigate(`/workflow-studio?workflowId=${encodeURIComponent(id)}`, { replace: true });
  }

  // Loads the real, previously-saved draft graph whenever the workflow id changes (from the URL,
  // e.g. a Project's "Workflows" tab, or StudioResourcesPanel) - see this file's own header for
  // why this previously just left whatever graph happened to already be on screen. A brand-new
  // workflow (zero draft versions saved yet) resolves to EMPTY_GRAPH, not an error.
  useEffect(() => {
    const fromUrl = searchParams.get('workflowId');
    const id = fromUrl ?? '';
    setWorkflowId(id);
    setSelectedNodeId(null);
    setSelectedEdgeId(null);
    setSimulationResult(null);
    setPublishState({ kind: 'idle' });
    setAutosaveStatus({ kind: 'idle' });
    setDraftError(null);
    // A different workflow has no relation to the previous one's concurrency base or conflict.
    baseVersionIdRef.current = null;
    setConflict(null);
    setConflictResolveError(null);
    setVersionsDrawerTab(null);

    if (!id) {
      store.dispatch({ type: 'LOAD_GRAPH', graph: EMPTY_GRAPH });
      // No workflow to autosave against - null (as opposed to a JSON string) means "nothing to
      // compare against," which the autosave effect below also treats as "don't save."
      lastSavedGraphJsonRef.current = null;
      return;
    }

    let cancelled = false;
    setDraftLoading(true);
    // Loads the HEAD (newest version of any status), not just the newest Draft: once the newest
    // version has been promoted it is no longer a Draft, and loading an older draft instead would
    // silently show stale content. The head's id becomes the optimistic-concurrency base.
    versionsClient
      .getHead(id)
      .then((head) => {
        if (cancelled) return;
        const loaded = head?.graph ?? EMPTY_GRAPH;
        baseVersionIdRef.current = head?.version.versionId ?? null;
        store.dispatch({ type: 'LOAD_GRAPH', graph: loaded });
        // What we just loaded IS the latest saved draft - seed the comparison baseline so autosave
        // doesn't immediately fire a no-op save for content that's already saved.
        lastSavedGraphJsonRef.current = JSON.stringify(loaded);
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        setDraftError(err instanceof ApiError ? err.message : 'Failed to load this workflow.');
        store.dispatch({ type: 'LOAD_GRAPH', graph: EMPTY_GRAPH });
        // The real draft failed to load - do NOT seed the baseline to EMPTY_GRAPH's JSON, or a
        // subsequent edit's autosave could silently overwrite a draft we never actually saw.
        lastSavedGraphJsonRef.current = null;
      })
      .finally(() => {
        if (!cancelled) setDraftLoading(false);
      });

    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [searchParams]);

  // handleSelectNode / handleSelectEdge (incl. the two-click Connect mode) moved into
  // useCanvasController - see that file's header.

  /** Adds a new, DISCONNECTED node of the given registered type - the modal palette's own flow,
   * kept for intentionally authoring a node to wire up later (e.g. a second branch start), distinct
   * from the inline "add next step" flow below which always connects immediately. */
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

  /**
   * The inline "add next step" flow (AddNextNodeMenu.tsx, opened from a node's own "+" trigger in
   * NodeShape.tsx): creates the new node AND connects it from `fromNodeId` in one atomic
   * ADD_NODE_WITH_EDGE action, then selects the new node for immediate editing - one click, one
   * undo step, no modal.
   */
  function handleAddNextNode(fromNodeId: string, typeId: string): void {
    const existingIds = new Set(store.graph.nodes.map((n) => n.nodeId));
    const nodeId = generateNodeId(existingIds, typeId);
    const definition = nodeTypes?.get(typeId);

    const existingEdgeIds = new Set(store.graph.edges.map((e) => e.edgeId));
    let n = 1;
    let edgeId = `e-${fromNodeId}-${nodeId}-${n}`;
    while (existingEdgeIds.has(edgeId)) {
      n += 1;
      edgeId = `e-${fromNodeId}-${nodeId}-${n}`;
    }

    store.dispatch({
      type: 'ADD_NODE_WITH_EDGE',
      node: { nodeId, nodeType: typeId, displayName: definition?.displayName ?? typeId, properties: {} },
      edge: { edgeId, fromNodeId, toNodeId: nodeId, conditionType: 'Always' },
    });
    setSelectedNodeId(nodeId);
    setSelectedEdgeId(null);
  }

  /**
   * Added 2026-11-01, per the user's own request: "based on the chat box, ai should be able to
   * build/edit/update the workflow nodes." Applies a validated batch of AI-proposed operations
   * (already translated to real GraphAction values and already checked against the live graph/
   * node-type registry by WorkflowStudioChatPanel's own parseAiWorkflowEditBlock - this function
   * trusts that validation, the same way handleAddNextNode trusts its own caller) as one atomic,
   * undoable APPLY_BATCH dispatch, then clears selection and any now-stale publish result exactly
   * like any other wholesale graph change.
   */
  function handleApplyAiBatch(actions: readonly GraphAction[]): void {
    store.dispatch({ type: 'APPLY_BATCH', actions: actions as Exclude<GraphAction, { type: 'LOAD_GRAPH' | 'UNDO' | 'REDO' | 'APPLY_BATCH' }>[] });
    setSelectedNodeId(null);
    setSelectedEdgeId(null);
    setPublishState({ kind: 'idle' });
  }

  /** Replaces the current graph document wholesale with the real atlas §02 / WorkflowReplayTests fixture, resetting selection, any prior simulation trace, and any prior publish result. */
  function handleLoadSample(): void {
    store.dispatch({ type: 'LOAD_GRAPH', graph: ATLAS_SAMPLE_GRAPH });
    setSelectedNodeId(null);
    setSelectedEdgeId(null);
    setSimulationResult(null);
    setPublishState({ kind: 'idle' });
  }

  /**
   * Replaces the canvas with `next` (a template or a validated import) as ONE undo step, via APPLY_BATCH
   * rather than LOAD_GRAPH (which resets history). Autosave then persists it like any other edit.
   */
  function replaceGraphUndoably(next: WorkflowGraph): void {
    store.dispatch({ type: 'APPLY_BATCH', actions: buildReplaceGraphActions(store.graph, next) });
    setSelectedNodeId(null);
    setSelectedEdgeId(null);
    setSimulationResult(null);
    setPublishState({ kind: 'idle' });
  }

  function handleApplyTemplate(template: WorkflowTemplate): void {
    replaceGraphUndoably(template.graph);
    galleryDismissedRef.current.add(workflowId);
    setTemplatesOpen(false);
  }

  function handleCloseTemplates(): void {
    galleryDismissedRef.current.add(workflowId);
    setTemplatesOpen(false);
  }

  // Show the starter gallery once when an empty workflow has finished loading. lastSavedGraphJsonRef is
  // set only after the load completes, which keeps this from flashing before the real draft arrives.
  useEffect(() => {
    if (!workflowId || draftLoading || draftError || lastSavedGraphJsonRef.current === null) return;
    if (galleryDismissedRef.current.has(workflowId)) return;
    if (isEmptyGraph(store.graph)) setTemplatesOpen(true);
  }, [workflowId, draftLoading, draftError, store.graph]);

  /** Runs the real GraphSimulator dry run against the current graph document and stores its trace for SimulationPanel. */
  function handleRunSimulation(): void {
    if (!simulator) return;
    setSimulationResult(simulator.run(store.graph));
  }

  /**
   * Submits the current graph document as a new draft version via the real HttpWorkflowPublishClient.
   *
   * Steps:
   * 1. Require a non-empty workflow id (open one from the left panel or a Project's Workflows tab first).
   * 2. Call IWorkflowPublishClient.saveDraft under the real signed-in session's own user id (no
   *    dev token is minted - see publishClient.ts's own header for why).
   * 3. Map its three real outcomes to the toolbar's own PublishUiState, never leaving the UI in a
   *    silent/ambiguous "publishing forever" state.
   */
  async function handlePublish(): Promise<void> {
    if (!workflowId.trim()) {
      setPublishState({ kind: 'failed', message: 'Open a workflow first - pick one from the left panel or a Project\'s Workflows tab.' });
      return;
    }
    if (isSavingRef.current) {
      // The autosave loop below (or another explicit click) is already saving this exact moment -
      // let it finish rather than racing a second concurrent POST for the same workflow.
      return;
    }
    isSavingRef.current = true;
    setPublishState({ kind: 'publishing' });
    const graphAtSaveTime = store.graph;
    try {
      const authorId = session?.userId ?? '';
      const result = await publishClient.saveDraft(workflowId.trim(), graphAtSaveTime, authorId, baseVersionIdRef.current);
      if (result.kind === 'saved') {
        setPublishState({ kind: 'succeeded', workflowVersionId: result.workflowVersionId });
        lastSavedGraphJsonRef.current = JSON.stringify(graphAtSaveTime);
        baseVersionIdRef.current = result.workflowVersionId;
        setVersionsRefreshKey(result.workflowVersionId);
        setAutosaveStatus({ kind: 'idle' });
      } else if (result.kind === 'conflict') {
        // Someone else saved a newer version. Nothing was written; the banner makes the author choose.
        setPublishState({ kind: 'idle' });
        setAutosaveStatus({ kind: 'conflict' });
        setConflict({ message: result.message });
      } else if (result.kind === 'workflow-not-found') {
        setPublishState({ kind: 'failed', message: `Workflow "${workflowId}" was not found for this tenant.` });
      } else {
        setPublishState({ kind: 'failed', message: result.error });
      }
    } catch (err) {
      setPublishState({ kind: 'failed', message: err instanceof Error ? err.message : 'Unknown error.' });
    } finally {
      isSavingRef.current = false;
    }
  }

  /**
   * Added 2026-11-01, per the user's own feedback: "workflow should be saved in draft status,
   * users don't have to start out every single time." Debounced background save of the current
   * graph as a new draft version, reusing the exact same IWorkflowPublishClient.saveDraft the
   * explicit Publish button calls - so closing the tab (or the browser crashing) a few seconds
   * after the last real edit never loses more than AUTOSAVE_DEBOUNCE_MS of work, without the
   * author having to remember to click anything.
   *
   * NOT gated on blockingIssueCount as a whole the way the explicit Publish button is - a draft is,
   * by definition, allowed to be incomplete, and most mid-authoring states (a freshly added node
   * with an empty required field) ARE blocking by that measure yet perfectly fine to autosave; the
   * Registry doesn't even check node-type property completeness. It IS gated on the narrower
   * hasStructuralBlockingIssue, because those specific codes are exactly what the real Registry's
   * WorkflowGraphDocument constructor rejects with a 422 regardless of Draft vs Published status -
   * see STRUCTURAL_VALIDATION_CODES's own doc comment for how this was discovered and why it's
   * scoped this way rather than either extreme (gate on everything, or gate on nothing).
   */
  useEffect(() => {
    if (!workflowId.trim() || draftLoading) return;
    // A save conflict is unresolved: do not keep trying to save over someone else's work. Cleared
    // by the author's explicit choice in the ConflictBanner, which also re-runs this effect.
    if (conflict) return;

    const currentJson = JSON.stringify(store.graph);
    if (currentJson === lastSavedGraphJsonRef.current) return; // nothing has actually changed

    if (hasStructuralBlockingIssue) {
      // The Registry would hard-reject this exact shape no matter what - don't even attempt the
      // call. This clears itself automatically on the next graph change once the author fixes it
      // (e.g. connects the node), since this effect re-runs on every store.graph change.
      setAutosaveStatus({ kind: 'blocked' });
      return;
    }

    setAutosaveStatus({ kind: 'pending' });
    const timer = window.setTimeout(() => {
      void (async () => {
        if (isSavingRef.current) return; // an explicit Publish is mid-flight right now - the next edit (or this debounce re-firing once it's done) will catch up
        isSavingRef.current = true;
        setAutosaveStatus({ kind: 'saving' });
        try {
          const authorId = session?.userId ?? '';
          const result = await publishClient.saveDraft(workflowId.trim(), store.graph, authorId, baseVersionIdRef.current);
          if (result.kind === 'saved') {
            lastSavedGraphJsonRef.current = currentJson;
            baseVersionIdRef.current = result.workflowVersionId;
            setVersionsRefreshKey(result.workflowVersionId);
            setAutosaveStatus({ kind: 'saved' });
          } else if (result.kind === 'conflict') {
            setAutosaveStatus({ kind: 'conflict' });
            setConflict({ message: result.message });
          } else if (result.kind === 'workflow-not-found') {
            setAutosaveStatus({ kind: 'failed', message: 'Workflow not found for this tenant.' });
          } else {
            setAutosaveStatus({ kind: 'failed', message: result.error });
          }
        } catch (err) {
          setAutosaveStatus({ kind: 'failed', message: err instanceof Error ? err.message : 'Unknown error.' });
        } finally {
          isSavingRef.current = false;
        }
      })();
    }, AUTOSAVE_DEBOUNCE_MS);

    return () => window.clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [store.graph, workflowId, draftLoading, hasStructuralBlockingIssue, conflict]);

  /** Loads a version fetched from the Registry into the editor as the new saved baseline: its id
   * becomes the concurrency base and its content the "nothing unsaved" reference, so autosave does
   * not immediately re-save what was just loaded. */
  function adoptServerVersion(detail: VersionDetail): void {
    store.dispatch({ type: 'LOAD_GRAPH', graph: detail.graph });
    baseVersionIdRef.current = detail.version.versionId;
    lastSavedGraphJsonRef.current = JSON.stringify(detail.graph);
    setVersionsRefreshKey(detail.version.versionId);
    setSelectedNodeId(null);
    setSelectedEdgeId(null);
    setPublishState({ kind: 'idle' });
    setAutosaveStatus({ kind: 'idle' });
  }

  /** Conflict choice 1: throw away local edits and load whatever is newest on the server. */
  async function handleReloadLatest(): Promise<void> {
    setConflictBusy(true);
    setConflictResolveError(null);
    try {
      const head = await versionsClient.getHead(workflowId.trim());
      if (head) adoptServerVersion(head);
      setConflict(null);
    } catch (err) {
      setConflictResolveError(err instanceof Error ? err.message : 'Could not load the latest version.');
    } finally {
      setConflictBusy(false);
    }
  }

  /**
   * Conflict choice 2: keep the local graph and save it as a NEW version on top of whatever is
   * newest now. The newest version's id is fetched first and used as the base, so this stays an
   * optimistic-concurrency save (if yet another editor sneaks in meanwhile it conflicts again,
   * rather than silently overwriting). Nothing is deleted - the other editor's version stays in
   * history.
   */
  async function handleSaveMineAnyway(): Promise<void> {
    setConflictBusy(true);
    setConflictResolveError(null);
    const graphAtSaveTime = store.graph;
    try {
      const head = await versionsClient.getHead(workflowId.trim());
      const result = await publishClient.saveDraft(workflowId.trim(), graphAtSaveTime, session?.userId ?? '', head?.version.versionId ?? null);
      if (result.kind === 'saved') {
        baseVersionIdRef.current = result.workflowVersionId;
        lastSavedGraphJsonRef.current = JSON.stringify(graphAtSaveTime);
        setVersionsRefreshKey(result.workflowVersionId);
        setConflict(null);
        setAutosaveStatus({ kind: 'saved' });
      } else if (result.kind === 'conflict') {
        setConflictResolveError('Another newer version was saved just now. Try again.');
      } else if (result.kind === 'workflow-not-found') {
        setConflictResolveError('This workflow was not found for this tenant.');
      } else {
        setConflictResolveError(result.error);
      }
    } catch (err) {
      setConflictResolveError(err instanceof Error ? err.message : 'Could not save.');
    } finally {
      setConflictBusy(false);
    }
  }

  return (
    <div className="flex h-full -m-6">
      <StudioResourcesPanel selectedProjectId={selectedProjectId} currentWorkflowId={workflowId} onOpenWorkflow={handleOpenWorkflow} />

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
          onSaveVersion={() => void handlePublish()}
          publishState={publishState}
          autosaveStatus={autosaveStatus}
          versionsDrawerTab={versionsDrawerTab}
          onToggleVersionsDrawer={(tab) => {
            setRunDrawerOpen(false);
            setTriggersOpen(false);
            setVersionsDrawerTab((current) => (current === tab ? null : tab));
          }}
          onToggleRunPanel={() => {
            setVersionsDrawerTab(null);
            setTriggersOpen(false);
            setRunDrawerOpen((v) => !v);
          }}
          runPanelOpen={runDrawerOpen}
          runActive={runSession.phase === 'starting' || runSession.phase === 'watching'}
          onToggleTriggers={() => {
            setVersionsDrawerTab(null);
            setRunDrawerOpen(false);
            setTriggersOpen((v) => !v);
          }}
          triggersOpen={triggersOpen}
          conflictActive={conflict !== null}
          onOpenTemplates={() => setTemplatesOpen(true)}
          collaborationTab={collaborationTab}
          onToggleCollaboration={(tab) => setCollaborationTab((current) => (current === tab ? null : tab))}
          openCommentThreads={openCommentThreads}
          onLoadSample={handleLoadSample}
          configDrawerOpen={configDrawerOpen}
          onToggleConfigDrawer={() => setConfigDrawerOpen((v) => !v)}
          layoutDirection={layoutDirection}
          onToggleLayoutDirection={() => setLayoutDirection((d) => (d === 'horizontal' ? 'vertical' : 'horizontal'))}
        />

        {conflict && (
          <ConflictBanner
            message={conflict.message}
            busy={conflictBusy}
            resolveError={conflictResolveError}
            onReloadLatest={() => void handleReloadLatest()}
            onSaveMine={() => void handleSaveMineAnyway()}
          />
        )}

        <div className="flex items-center gap-2 px-2 py-1.5 border-b border-line bg-surface-2">
          <button
            type="button"
            onClick={() => setIsPaletteOpen(true)}
            className="btn-secondary px-2.5 py-1 text-xs flex items-center gap-1.5"
          >
            <IconPlus size={14} /> Add disconnected node
          </button>
          <span className="text-xs text-ink-muted">
            Tip: hover any node and click its <span className="text-accent">+</span> to add and connect the next step in one click.
          </span>
          <div className="flex-1" />
          {draftLoading && <span className="text-xs text-ink-soft">Loading workflow…</span>}
          {draftError && (
            <span className="text-xs text-danger" role="alert">
              {draftError}
            </span>
          )}
          {!draftLoading && !draftError && workflowId && (
            <span className="text-[11px] text-ink-muted" title={workflowId}>
              {workflowName ?? workflowId}
            </span>
          )}
        </div>

        {/* The actual fix for the zoom-bar-scrolls-away bug needs TWO separate boxes, not one:
            - an OUTER box (`relative`, but itself NEVER scrolls) that is the real, fixed viewport
              corner everything else anchors to;
            - an INNER box (`absolute inset-0 overflow-auto`) that fills the outer box exactly and
              is the one that actually scrolls GraphCanvas's content.
            The zoom bar is a SIBLING of the inner scrolling box, not a descendant of it - this
            matters because an absolutely-positioned element whose containing block IS the
            scrolling element is still part of that element's own scrollable content (a real CSS
            gotcha: `position:relative; overflow:auto` on the SAME node does not exempt its own
            absolutely-positioned children from scrolling with it). Making the inner scroller a
            separate node from the outer positioning context is what actually keeps the bar pinned
            to the visible corner regardless of how far the zoomed canvas has been scrolled. */}
        <div ref={canvasViewportRef} className="relative min-w-0 flex-1 min-h-0">
          <div ref={canvasScrollRef} className="absolute inset-0 overflow-auto">
            <GraphCanvas
              graph={store.graph}
              nodeTypes={nodeTypes ?? new Map()}
              positions={canvasLayout.positions}
              selectedNodeIds={selectedNodeIds}
              selectedEdgeId={selectedEdgeId}
              nodeIdsWithBlockingIssues={nodeIdsWithBlockingIssues}
              onSelectNode={handleSelectNode}
              onSelectEdge={handleSelectEdge}
              onSetNodeSelection={handleSetNodeSelection}
              onClearSelection={handleClearSelection}
              onAddNextNode={handleAddNextNode}
              onConnectNodes={handleConnectNodes}
              onReconnectEdge={handleReconnectEdge}
              onMoveNodes={canvasLayout.setNodePositions}
              direction={layoutDirection}
              zoom={zoom}
              runVisuals={runVisuals}
            />
          </div>

          {/* Zoom controls - floating over the bottom-right corner of the VISIBLE canvas viewport
              (the OUTER box above, not the inner scrolling one), matching the convention most
              diagramming tools (Figma, Miro, draw.io) use, so it stays reachable regardless of
              scroll position without taking a permanent slot in StudioToolbar. */}
          <div className="absolute bottom-3 right-3 flex flex-col items-end gap-2">
          {/* Minimap stacked above the tool strip + zoom bar so none of the overlays collide. */}
          {overlays.minimap && <CanvasMinimap positions={canvasLayout.positions} selectedNodeIds={selectedNodeIds} zoom={zoom} scrollRef={canvasScrollRef} />}
          <div className="flex items-center gap-2">
          {overlays.tools && (
          <CanvasTools
            nodes={store.graph.nodes}
            onFit={handleFitToScreen}
            onTidy={canvasLayout.tidy}
            tidyDisabled={!canvasLayout.hasOverrides}
            layoutSaveStatus={canvasLayout.saveStatus}
            onPickNode={handlePickSearchNode}
            searchInputRef={canvasSearchInputRef}
          />
          )}
          <div className="flex items-center gap-1 rounded-md border border-border bg-surface p-1 shadow-sm">
            <button
              type="button"
              onClick={zoomOut}
              disabled={zoom <= MIN_ZOOM}
              aria-label="Zoom out"
              title="Zoom out"
              className="flex h-7 w-7 items-center justify-center rounded-sm text-sm text-ink hover:bg-surface-2 disabled:opacity-40"
            >
              −
            </button>
            <button
              type="button"
              onClick={resetZoom}
              aria-label="Reset zoom to 100%"
              title="Reset zoom"
              className="min-w-[3.5rem] rounded-sm px-1.5 py-1 text-xs text-ink-soft hover:bg-surface-2"
            >
              {Math.round(zoom * 100)}%
            </button>
            <button
              type="button"
              onClick={zoomIn}
              disabled={zoom >= MAX_ZOOM}
              aria-label="Zoom in"
              title="Zoom in"
              className="flex h-7 w-7 items-center justify-center rounded-sm text-sm text-ink hover:bg-surface-2 disabled:opacity-40"
            >
              +
            </button>
          </div>
          </div>
          </div>
        </div>

        {configDrawerOpen && (
          <WorkflowConfigDrawer
            graph={store.graph}
            onClose={() => setConfigDrawerOpen(false)}
            knownNodeTypeIds={nodeTypes ? new Set(nodeTypes.keys()) : undefined}
            onImportGraph={replaceGraphUndoably}
            canvasHasContent={!isEmptyGraph(store.graph)}
            exportName={workflowName ?? workflowId}
          />
        )}

        {collaborationTab && (
          <StudioCollaborationDrawer
            tab={collaborationTab}
            onTabChange={setCollaborationTab}
            onClose={() => setCollaborationTab(null)}
            client={collaborationClient}
            workflowId={workflowId.trim()}
            currentUserId={session?.userId}
            graph={store.graph}
            selectedNodeId={selectedNodeId}
            onSelectNode={(nodeId) => {
              setSelectedNodeId(nodeId);
              setSelectedEdgeId(null);
            }}
            onOpenThreadCount={setOpenCommentThreads}
          />
        )}

        {templatesOpen && <TemplateGalleryDialog canvasHasContent={!isEmptyGraph(store.graph)} onApply={handleApplyTemplate} onClose={handleCloseTemplates} />}

        {runDrawerOpen && (
          <RunPanel
            workflowId={workflowId.trim()}
            versionsClient={versionsClient}
            session={runSession}
            controls={runControls}
            hasUnsavedChanges={graphJson !== lastSavedGraphJsonRef.current}
            refreshKey={versionsRefreshKey}
            onOpenPromote={() => {
              setRunDrawerOpen(false);
              setVersionsDrawerTab('promote');
            }}
            onClose={() => setRunDrawerOpen(false)}
            onSelectNode={(nodeId) => {
              setSelectedNodeId(nodeId);
              setSelectedEdgeId(null);
            }}
          />
        )}

        {triggersOpen && <TriggersPanel workflowId={workflowId.trim()} client={triggersClient} onClose={() => setTriggersOpen(false)} />}

        {versionsDrawerTab && (
          <StudioVersionsDrawer
            tab={versionsDrawerTab}
            onTabChange={setVersionsDrawerTab}
            onClose={() => setVersionsDrawerTab(null)}
            versionsClient={versionsClient}
            promotionClient={promotionClient}
            workflowId={workflowId}
            currentUserId={session?.userId}
            refreshKey={versionsRefreshKey}
            hasUnsavedChanges={graphJson !== lastSavedGraphJsonRef.current}
            onRestored={adoptServerVersion}
          />
        )}
      </div>

      {/* Right pane: inspectors (only when something needs attention) above the AI chat. */}
      <aside className="w-96 flex-shrink-0 border-l border-line bg-surface flex flex-col">
        {(selectedNode || selectedEdge || blockingIssues.length > 0 || simulationResult) && (
          <div className="max-h-[45%] overflow-y-auto border-b border-line bg-surface-2 flex flex-col">
            {selectedNode && (
              <BoundNodePropertyEditor
                node={selectedNode}
                definition={nodeTypes?.get(selectedNode.nodeType)}
                graph={store.graph}
                registry={nodeTypes}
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
          <WorkflowStudioChatPanel
            client={chatClient}
            graphJson={graphJson}
            graph={store.graph}
            nodeTypes={nodeTypes ?? new Map()}
            onApplyBatch={handleApplyAiBatch}
            workflowId={workflowId.trim()}
            projectId={selectedProjectId}
            currentUserId={session?.userId ?? null}
          />
        </div>
      </aside>

      {isPaletteOpen && (
        <Dialog title="Add a disconnected node" onClose={() => setIsPaletteOpen(false)}>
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
