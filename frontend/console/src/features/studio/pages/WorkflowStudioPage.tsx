// File: WorkflowStudioPage.tsx
// Updated for build-release-console: Studio is for EDITING the draft. The Versions / Promote / Run /
// Triggers drawers moved out. "Promote..." navigates to the workflow's release page (Promotions tab),
// "Test run" opens a dialog (JSON input, unsaved-edits and nothing-promoted checks), then starts a run of
// the promoted version and navigates to it in Runs, and a small "Restore a
// recent version" dialog (More menu) keeps the one editing-time version need. View config and
// Comments moved into More.
//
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
// Updated 2026-11-08 (build-console-design-system): canvas actions and zoom are shared Toolbars; the AI chat pane is shown only to people with the workflow-author permission.
// Updated 2026-11-15 (build-console-nav-consolidation): the right column is one full-height dock (StudioRightDock) with Properties and Assistant tabs, an optional split, a resizable width and a collapse-to-strip; the panels' content is unchanged.
// Updated 2026-11-25 (owner, final polish): the Project tab / workflows browser (StudioResourcesPanel) and the Triggers tab left the canvas; the project shows only in the header subtitle.
// Updated 2026-11-11 (build-project-scoping): the project scope is read from the URL (`?projectId=`), not a stored selection; changing it does not reload the open workflow.
// Updated 2026-11-25 (polish part 3): the canvas page no longer shows a project picker; the project appears only in the canvas header subtitle ("Project X").
// Updated 2026-11-11 (build-tenant-switcher): the project selector was rendered in the Studio toolbar (it left the application header).
// Updated 2026-11-11 (build-user-docs): the toolbar carries a "?" link to the Workflow Studio guide page.
// Updated 2026-11-24 (build-console-polish part 3, step 2): layout only. A white header (breadcrumb back to the Workflow Studio list, name, Draft chip,
// Test run / Save / Request promotion, and the Canvas / Versions / Comments tabs) sits above a Steps palette, the canvas and the Properties dock. Versions shows the release page's own panel here; triggers are set in Environments (a plain link in the header); Comments opens the existing comments drawer.
// Updated 2026-11-25 (build-canvas-connectors, pass C): one header row (breadcrumb, name, Draft chip, info button with the project and triggers note, tabs, actions); one canvas toolbar row (Undo, Redo | + Add node, Connect, direction | Focus, More); the tip floats at the canvas top-left and can be dismissed; Focus mode hides the app nav, app header, page header and toolbar behind a single 44px bar (Esc or "Exit focus" returns; leaving the page also exits). The palette, dock and bottom-right controls are unchanged in every mode.
// Every handler, permission and the canvas behaviour are the existing ones; Validate has no existing action, so it is not offered (validation already shows
// live in the Properties dock and gates Save).

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { VersionHistoryPanel } from '@/features/release/components/VersionHistoryPanel';
import { StudioCanvasHeader, type StudioTab } from '../components/Header/StudioCanvasHeader';
import { StudioFocusBar } from '../components/Focus/StudioFocusBar';
import { useFocusEscape } from '../components/Focus/useFocusEscape';
import { CanvasTip } from '../components/Canvas/CanvasTip';
import { setFocusMode, useFocusMode } from '@/shared/hooks/useFocusMode';
import { StudioLeftPane } from '../components/LeftPane/StudioLeftPane';
import { StudioLifecycleActions } from '../components/Toolbar/StudioToolbar';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { useWorkflowAutosave } from '../state/useWorkflowAutosave';
import { useAgentVersionInfo } from '../state/useAgentVersionPins';
import { useCapabilityUse } from '../state/useCapabilityUse';
import { useClients } from '@/shared/api/ClientProvider';
import { ATLAS_SAMPLE_GRAPH } from '../domain/__fixtures__/atlasSampleGraph';
import type { EdgeConditionType, WorkflowGraph } from '../domain/types';
import { GraphSimulator } from '../domain/simulation/GraphSimulator';
import type { SimulationResult } from '../domain/simulation/IGraphSimulator';
import { GraphValidator } from '../domain/validation/GraphValidator';
import { GraphCanvas } from '../components/Canvas/GraphCanvas';
import { CanvasMinimap } from '../components/Canvas/CanvasMinimap';
import { CanvasTools } from '../components/Canvas/CanvasTools';
import { useDotsPreference, useWheelZoom } from '@flow-canvas';
import type { LayoutDirection } from '../components/Canvas/layout';
import { WorkflowConfigDrawer } from '../components/ConfigDrawer/WorkflowConfigDrawer';
import { StudioCollaborationDrawer, type CollaborationTab } from '../components/Comments/StudioCollaborationDrawer';
import { TemplateGalleryDialog } from '../components/Templates/TemplateGalleryDialog';
import { HttpCollaborationClient } from '../api/collaborationClient';
import { buildReplaceGraphActions, isEmptyGraph } from '../domain/templates/replaceGraph';
import type { WorkflowTemplate } from '../domain/templates/workflowTemplates';
import { EdgeInspector } from '../components/PropertyEditor/EdgeInspector';
import { BoundNodePropertyEditor } from '../components/PropertyEditor/BoundNodePropertyEditor';
import { NodePaletteDialog } from '../components/Palette/NodePaletteDialog';
import { SimulationPanel } from '../components/SimulationPanel/SimulationPanel';
import { StudioToolbar, type AutosaveStatus, type PublishUiState } from '../components/Toolbar/StudioToolbar';
import { ValidationPanel } from '../components/ValidationPanel/ValidationPanel';
import { Button, Toolbar } from '@/shared/ui';
import { AuthorOnlyChatPanel } from '../components/ChatPanel/AuthorOnlyChatPanel';
import { StudioRightDock } from '../components/Dock/StudioRightDock';
import { useConnectorCatalog } from '../state/useConnectorCatalog';
import { useCanvasController } from '../state/useCanvasController';
import { useCanvasLayout } from '../state/useCanvasLayout';
import { planAddNext, planDragOutOfLoop, planDropIntoLoop, planPropertyChange } from '../state/loopFrameOps';
import { useGraphStore } from '../state/useGraphStore';
import { useWorkflowIdentity } from '../state/useWorkflowName';
import type { GraphAction } from '../state/graphHistoryReducer';
import { ApiError } from '@/shared/api/errors';
import { HttpWorkflowPublishClient } from '../api/publishClient';
import { HttpVersionsClient, type VersionDetail } from '../api/versionsClient';
import { ConflictBanner } from '../components/Versions/ConflictBanner';
import { TestRunDialog } from '../components/TestRun/TestRunDialog';
import { RecentVersionsDialog } from '../components/Versions/RecentVersionsDialog';
import { HttpWorkflowStudioChatClient } from '../api/workflowStudioChatClient';
import { requiredDefaults } from '../domain/nodeTypes/requiredDefaults';
import { useAuth } from '@/features/auth/AuthContext';
import { useCanDo } from '@/features/auth/permissionMatrix';
import { HttpRunsClient } from '../api/runsClient';
import { useTestRun } from '../state/useTestRun';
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
/** localStorage key of the remembered "Show dots" choice. */
const DOTS_STORAGE_KEY = 'studio.canvas.showDots';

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
const collaborationClient = new HttpCollaborationClient();
const runsClient = new HttpRunsClient();

/** The full Workflow Studio screen: left resources pane, center canvas, right AI chat. */
export function WorkflowStudioPage() {
  const { session } = useAuth();
  // Saving needs the workflow-author permission and Test run needs the run-start permission (UX only; the servers re-check every call).
  const canAuthor = useCanDo('workflow.author');
  const canStartRun = useCanDo('run.start');
  // The project scope is the URL's `projectId` parameter (absent = All projects); there is no stored selection.
  const { projectId: selectedProjectId } = useProjectScope();
  const [searchParams] = useSearchParams();
  const navigate = useNavigate();
  const catalog = useConnectorCatalog();
  const store = useGraphStore(EMPTY_GRAPH);
  // Which section of the page is showing; Comments is shown whenever the comments drawer is open.
  const [studioTab, setStudioTab] = useState<StudioTab>('canvas');
  // Focus mode: the app shell hides its nav and header (it reads the shared flag); leaving this page always turns it off.
  const focusMode = useFocusMode();
  const exitFocus = useCallback(() => setFocusMode(false), []);
  useFocusEscape(focusMode, exitFocus);
  useEffect(() => () => setFocusMode(false), []);

  const [workflowId, setWorkflowId] = useState(() => searchParams.get('workflowId') ?? '');
  const [draftLoading, setDraftLoading] = useState(false);
  const [draftError, setDraftError] = useState<string | null>(null);
  // Added 2026-11-01, per the user's own request to show the open workflow's real name instead of
  // its raw GUID near the toolbar - see useWorkflowName.ts's own header for the resolution order.
  const { name: workflowName, projectName: workflowProjectName } = useWorkflowIdentity(workflowId, selectedProjectId);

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
  // The dot grid is on by default and remembered per user.
  const [showDots, setShowDots] = useDotsPreference(DOTS_STORAGE_KEY);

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
  // Bumped whenever a different workflow opens, so a save that finishes afterwards knows it is stale.
  const loadGenerationRef = useRef(0);
  // Set when the Registry refused a save with 409. While non-null, autosave is paused and the
  // ConflictBanner asks the author to choose; nothing is resolved automatically.
  const [conflict, setConflict] = useState<{ message: string } | null>(null);
  const [conflictBusy, setConflictBusy] = useState(false);
  const [conflictResolveError, setConflictResolveError] = useState<string | null>(null);
  // Studio's small "restore a recent version of my draft" dialog (More menu). The full history,
  // compare and promote live on the workflow's release page.
  const [recentVersionsOpen, setRecentVersionsOpen] = useState(false);
  // Test run: the toolbar button opens TestRunDialog (input + promoted-version checks); confirming it
  // starts a run of the promoted version, then navigates to it in Runs.
  const [testRunDialogOpen, setTestRunDialogOpen] = useState(false);
  const { state: testRunState, start: handleTestRun, reset: resetTestRun } = useTestRun(workflowId, runsClient);
  // Floating canvas chrome (minimap, tools strip) is dropped when a drawer leaves the canvas short.
  const canvasViewportRef = useRef<HTMLDivElement>(null);
  const overlays = overlayVisibility(useElementHeight(canvasViewportRef));

  const nodeTypes = catalog.status === 'loading' ? undefined : catalog.registry;

  // currentWorkflowId lets the workflow.call node type reject a self-call while authoring, rather
  // than only at runtime (where the Agent Runner also refuses it).
  // agentVersionPins is the catalog's answer for each pinned agent version, so an unpublished pin is flagged while editing.
  const { agentCatalogClient } = useClients();
  // agentContracts adds each pinned version's input and output schema: typed bindings, type-mismatch and needs_review warnings.
  const { pins: agentVersionPins, contracts: agentContracts, capabilities: agentCapabilities } = useAgentVersionInfo(store.graph, agentCatalogClient);
  // capabilityUse: what each pinned agent version can use and whether this project has an approved link to each connection. The inspector's Can use list and the validate warning share it.
  const capabilityUse = useCapabilityUse(agentCapabilities, selectedProjectId);
  const validator = useMemo(
    () => (nodeTypes ? new GraphValidator(nodeTypes, { currentWorkflowId: workflowId || undefined, agentVersionPins, agentContracts, capabilityUse }) : null),
    [nodeTypes, workflowId, agentVersionPins, agentContracts, capabilityUse],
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
  // Ctrl/Cmd+wheel and trackpad pinch zoom toward the pointer within the same 40%-200% bounds as the buttons; a plain wheel scrolls.
  useWheelZoom({ viewportRef: canvasScrollRef, zoom, onZoomChange: setZoom, minZoom: MIN_ZOOM, maxZoom: MAX_ZOOM });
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

  // Loads the real, previously-saved draft graph whenever the workflow id changes (from the URL,
  // e.g. a Project's "Workflows" tab, or StudioResourcesPanel) - see this file's own header for
  // why this previously just left whatever graph happened to already be on screen. A brand-new
  // workflow (zero draft versions saved yet) resolves to EMPTY_GRAPH, not an error.
  useEffect(() => {
    const fromUrl = searchParams.get('workflowId');
    const id = fromUrl ?? '';
    loadGenerationRef.current += 1;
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
    setRecentVersionsOpen(false);
    setTestRunDialogOpen(false);
    resetTestRun();

    if (!id) {
      store.dispatch({ type: 'LOAD_GRAPH', graph: EMPTY_GRAPH });
      // No workflow to autosave against - null (as opposed to a JSON string) means "nothing to
      // compare against," which autosave treats as "don't save." Also clears a load this just
      // abandoned, whose cleanup stops it from ever clearing the flag itself.
      lastSavedGraphJsonRef.current = null;
      setDraftLoading(false);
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
        // Says what it means for the author, not just what went wrong: the canvas below is a placeholder,
        // and anything done on it can't be saved.
        const reason = err instanceof ApiError ? err.message : 'Unknown error.';
        setDraftError(`This workflow didn't load, so what you see isn't it and nothing here will be saved. Reload before editing. (${reason})`);
        store.dispatch({ type: 'LOAD_GRAPH', graph: EMPTY_GRAPH });
        // The real draft failed to load, and the canvas now shows an empty placeholder. A null
        // baseline stops autosave saving that over a draft we never saw (see useWorkflowAutosave),
        // and handlePublish refuses too, so say plainly that nothing here will be saved.
        lastSavedGraphJsonRef.current = null;
        setAutosaveStatus({ kind: 'failed', message: 'Not saved: this workflow did not load.' });
      })
      .finally(() => {
        if (!cancelled) setDraftLoading(false);
      });

    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [searchParams.get('workflowId')]);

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
      node: { nodeId, nodeType: typeId, displayName: definition?.displayName ?? typeId, properties: requiredDefaults(definition) },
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

    // One undo step: the new node and its edge, and (inside a For Each) the line back to the loop moved onto the new step, or a Max items default.
    store.dispatch({
      type: 'APPLY_BATCH',
      actions: planAddNext(store.graph, fromNodeId, { nodeId, nodeType: typeId, displayName: definition?.displayName ?? typeId, properties: requiredDefaults(definition) }),
    });
    setSelectedNodeId(nodeId);
    setSelectedEdgeId(null);
  }

  /** A loose step was released inside a For Each frame: wire it in (first step from the loop, line back from the last), as one undo step. */
  function handleDropIntoLoop(loopNodeId: string, nodeId: string): void {
    const actions = planDropIntoLoop(store.graph, loopNodeId, nodeId);
    if (actions) store.dispatch({ type: 'APPLY_BATCH', actions });
  }

  /** A body step was released outside its frame: join up its neighbours and reconnect it after the loop, as one undo step. */
  function handleDragOutOfLoop(loopNodeId: string, nodeId: string): void {
    const actions = planDragOutOfLoop(store.graph, loopNodeId, nodeId);
    if (actions) store.dispatch({ type: 'APPLY_BATCH', actions });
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
    replaceGraphUndoably(ATLAS_SAMPLE_GRAPH);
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

  /** Applies a template as one undo step and stops the gallery reopening for this workflow. */
  function handleApplyTemplate(template: WorkflowTemplate): void {
    replaceGraphUndoably(template.graph);
    galleryDismissedRef.current.add(workflowId);
    setTemplatesOpen(false);
  }

  /** Dismisses the gallery for this workflow, so it doesn't reopen on every edit of an empty canvas. */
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
    if (!canAuthor) {
      setPublishState({ kind: 'failed', message: 'Your personas do not allow saving workflows.' });
      return;
    }
    if (draftLoading) return;
    if (!workflowId.trim()) {
      setPublishState({ kind: 'failed', message: 'Open a workflow first - pick one from the left panel or a Project\'s Workflows tab.' });
      return;
    }
    if (lastSavedGraphJsonRef.current === null) {
      // The real draft was never seen (see the load effect), so this canvas is a placeholder, and
      // saving it would replace the workflow's head with no conflict check.
      setPublishState({ kind: 'failed', message: 'This workflow did not load, so it can\'t be saved. Reload the page first.' });
      return;
    }
    if (isSavingRef.current) {
      // The autosave loop below (or another explicit click) is already saving this exact moment -
      // let it finish rather than racing a second concurrent POST for the same workflow.
      setPublishState({ kind: 'failed', message: 'A save is already in progress. Try again in a moment.' });
      return;
    }
    isSavingRef.current = true;
    setPublishState({ kind: 'publishing' });
    const graphAtSaveTime = store.graph;
    const generation = loadGenerationRef.current;
    try {
      const authorId = session?.userId ?? '';
      const result = await publishClient.saveDraft(workflowId.trim(), graphAtSaveTime, authorId, baseVersionIdRef.current);
      // The author opened another workflow meanwhile: this result must not touch its baseline.
      if (generation !== loadGenerationRef.current) return;
      if (result.kind === 'saved') {
        setPublishState({ kind: 'succeeded', workflowVersionId: result.workflowVersionId });
        lastSavedGraphJsonRef.current = JSON.stringify(graphAtSaveTime);
        baseVersionIdRef.current = result.workflowVersionId;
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
      if (generation === loadGenerationRef.current) setPublishState({ kind: 'failed', message: err instanceof Error ? err.message : 'Unknown error.' });
    } finally {
      isSavingRef.current = false;
      rerunAutosave();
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
  const rerunAutosave = useWorkflowAutosave({
    workflowId,
    graph: store.graph,
    paused: draftLoading || conflict !== null || !canAuthor,
    structurallyBlocked: hasStructuralBlockingIssue,
    debounceMs: AUTOSAVE_DEBOUNCE_MS,
    lastSavedGraphJsonRef,
    baseVersionIdRef,
    isSavingRef,
    generationRef: loadGenerationRef,
    save: (id, graph, baseVersionId) => publishClient.saveDraft(id, graph, session?.userId ?? '', baseVersionId),
    onStatus: setAutosaveStatus,
    onConflict: (message) => setConflict({ message }),
  });

  /** Loads a version fetched from the Registry into the editor as the new saved baseline: its id
   * becomes the concurrency base and its content the "nothing unsaved" reference, so autosave does
   * not immediately re-save what was just loaded. */
  function adoptServerVersion(detail: VersionDetail): void {
    store.dispatch({ type: 'LOAD_GRAPH', graph: detail.graph });
    baseVersionIdRef.current = detail.version.versionId;
    lastSavedGraphJsonRef.current = JSON.stringify(detail.graph);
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
    const generation = loadGenerationRef.current;
    try {
      const head = await versionsClient.getHead(workflowId.trim());
      const result = await publishClient.saveDraft(workflowId.trim(), graphAtSaveTime, session?.userId ?? '', head?.version.versionId ?? null);
      if (generation !== loadGenerationRef.current) return;
      if (result.kind === 'saved') {
        baseVersionIdRef.current = result.workflowVersionId;
        lastSavedGraphJsonRef.current = JSON.stringify(graphAtSaveTime);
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

  /** Opens this workflow's release page on its Promotions tab (the lifecycle now lives there). */
  function handlePromote(): void {
    const id = workflowId.trim();
    if (id) navigate(`/release/workflows/${encodeURIComponent(id)}?tab=promotions`);
  }

  // The right pane holds the inspectors (when something needs attention) and, for authors only, the AI chat.
  const hasInspectorContent = Boolean(selectedNode || selectedEdge || blockingIssues.length > 0 || simulationResult);

  const shownTab: StudioTab = collaborationTab ? 'comments' : studioTab;
  const scopeQuery = selectedProjectId ? `?projectId=${encodeURIComponent(selectedProjectId)}` : '';
  const showSectionPanel = shownTab === 'versions';

  /** Switches section: Comments opens the existing comments drawer over the canvas; the others close it. */
  function handleTabChange(next: StudioTab): void {
    if (next === 'comments') {
      setStudioTab('canvas');
      setCollaborationTab('comments');
      return;
    }
    setCollaborationTab(null);
    setStudioTab(next);
  }

  return (
    <div className="-m-6 flex h-full flex-col">
      {!focusMode && (
      <StudioCanvasHeader
        listHref={`/workflow-studio${scopeQuery}`}
        name={workflowName ?? (workflowId || 'Workflow')}
        projectName={workflowProjectName || undefined}
        triggersHref={workflowId ? `/release/workflows/${encodeURIComponent(workflowId)}?tab=triggers` : undefined}
        tab={shownTab}
        onTabChange={handleTabChange}
        actions={
          <StudioLifecycleActions
            canAuthor={canAuthor}
            canStartRun={canStartRun}
            blockingIssueCount={blockingIssues.length}
            draftLoading={draftLoading}
            conflictActive={conflict !== null}
            publishState={publishState}
            autosaveStatus={autosaveStatus}
            hasWorkflow={workflowId.trim() !== ''}
            testRunState={testRunState}
            onSaveVersion={() => void handlePublish()}
            onTestRun={() => {
              resetTestRun();
              setStudioTab('canvas');
              setTestRunDialogOpen(true);
            }}
            onPromote={handlePromote}
          />
        }
      />
      )}

      {focusMode && (
        <StudioFocusBar
          name={workflowName ?? (workflowId || 'Workflow')}
          canUndo={store.canUndo}
          canRedo={store.canRedo}
          onUndo={store.undo}
          onRedo={store.redo}
          onAddNode={() => setIsPaletteOpen(true)}
          connectMode={connectMode}
          onToggleConnectMode={() => {
            setConnectMode((v) => !v);
            setPendingSourceNodeId(null);
          }}
          layoutDirection={layoutDirection}
          onToggleLayoutDirection={() => setLayoutDirection((d) => (d === 'horizontal' ? 'vertical' : 'horizontal'))}
          canAuthor={canAuthor}
          blockingIssueCount={blockingIssues.length}
          draftLoading={draftLoading}
          conflictActive={conflict !== null}
          publishState={publishState}
          onSaveVersion={() => void handlePublish()}
          onExit={exitFocus}
        />
      )}

      {shownTab === 'versions' && workflowId && (
        <div role="tabpanel" aria-label="Versions" className="min-h-0 flex-1 overflow-auto p-6">
          <VersionHistoryPanel
            client={versionsClient}
            workflowId={workflowId}
            refreshKey={baseVersionIdRef.current}
            hasUnsavedChanges={graphJson !== lastSavedGraphJsonRef.current}
            onRestored={(detail) => {
              adoptServerVersion(detail);
              setStudioTab('canvas');
            }}
            onPromote={() => handlePromote()}
          />
        </div>
      )}

      <div className={`min-h-0 flex-1 ${showSectionPanel ? 'hidden' : 'flex'}`}>
      <StudioLeftPane
        nodeTypes={nodeTypes ?? new Map()}
        onAddNode={handleAddNode}
        catalogStatus={catalog.status}
        catalogErrorMessage={catalog.status === 'error' ? catalog.message : undefined}
      />

      {/* Center pane: the entire workflow canvas. */}
      <div className="flex-1 min-w-0 flex flex-col">
        {!focusMode && (
        <StudioToolbar
          help="workflow-studio"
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
          canAuthor={canAuthor}
          canStartRun={canStartRun}
          publishState={publishState}
          autosaveStatus={autosaveStatus}
          hasWorkflow={workflowId.trim() !== ''}
          draftLoading={draftLoading}
          onTestRun={() => {
            resetTestRun();
            setTestRunDialogOpen(true);
          }}
          testRunState={testRunState}
          onPromote={handlePromote}
          lifecycleInHeader
          onOpenRecentVersions={() => setRecentVersionsOpen(true)}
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
          onAddNode={() => setIsPaletteOpen(true)}
          focusMode={focusMode}
          onToggleFocus={() => setFocusMode(true)}
        />
        )}

        {conflict && (
          <ConflictBanner
            message={conflict.message}
            busy={conflictBusy}
            resolveError={conflictResolveError}
            onReloadLatest={() => void handleReloadLatest()}
            onSaveMine={() => void handleSaveMineAnyway()}
          />
        )}

        {(draftLoading || draftError) && (
          <div className="flex items-center gap-2 border-b border-line bg-surface-2 px-2 py-1.5">
            {draftLoading && <span className="text-xs text-ink-soft">Loading workflow…</span>}
            {draftError && (
              <span className="text-xs text-danger" role="alert">
                {draftError}
              </span>
            )}
          </div>
        )}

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
          <CanvasTip userId={session?.userId} />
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
              onDropIntoLoop={handleDropIntoLoop}
              onDragOutOfLoop={handleDragOutOfLoop}
              direction={layoutDirection}
              zoom={zoom}
              showDots={showDots}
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
            showDots={showDots}
            onToggleDots={() => setShowDots(!showDots)}
          />
          )}
          <Toolbar label="Zoom" className="gap-1 rounded-md border border-border bg-surface p-1 shadow-sm">
            <Button variant="ghost" size="icon-sm" onClick={zoomOut} disabled={zoom <= MIN_ZOOM} aria-label="Zoom out" title="Zoom out">
              −
            </Button>
            <Button variant="ghost" size="sm" onClick={resetZoom} aria-label="Reset zoom to 100%" title="Reset zoom" className="min-w-[3.5rem]">
              {Math.round(zoom * 100)}%
            </Button>
            <Button variant="ghost" size="icon-sm" onClick={zoomIn} disabled={zoom >= MAX_ZOOM} aria-label="Zoom in" title="Zoom in">
              +
            </Button>
          </Toolbar>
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

        {testRunDialogOpen && (
          <TestRunDialog
            workflowId={workflowId.trim()}
            canvasGraph={store.graph}
            versionsClient={versionsClient}
            onRun={(inputJson) => {
              setTestRunDialogOpen(false);
              void handleTestRun(inputJson);
            }}
            onPromote={() => {
              setTestRunDialogOpen(false);
              handlePromote();
            }}
            onClose={() => setTestRunDialogOpen(false)}
          />
        )}
        {recentVersionsOpen && (
          <RecentVersionsDialog
            workflowId={workflowId.trim()}
            client={versionsClient}
            hasUnsavedChanges={graphJson !== lastSavedGraphJsonRef.current}
            onRestored={adoptServerVersion}
            onClose={() => setRecentVersionsOpen(false)}
          />
        )}
      </div>

      {/* Right dock (build-console-nav-consolidation): Properties and Assistant share one full-height pane; see StudioRightDock. */}
      {(canAuthor || hasInspectorContent) && (
        <StudioRightDock
          key={session?.userId ?? 'anonymous'}
          userId={session?.userId}
          selectionKey={selectedNodeId ?? selectedEdgeId}
          hasAssistant={canAuthor}
          properties={
            <div className="flex flex-col">
              {!hasInspectorContent && (
                <p className="p-4 text-sm text-ink-soft">Select a node or an edge on the canvas to edit its properties.</p>
              )}
              {selectedNode && (
                <BoundNodePropertyEditor
                  node={selectedNode}
                  workflowId={workflowId || undefined}
                  definition={nodeTypes?.get(selectedNode.nodeType)}
                  graph={store.graph}
                  registry={nodeTypes}
                  agentContracts={agentContracts}
                  capabilityUse={capabilityUse}
                  isStart={selectedNode.nodeId === store.graph.startNodeId}
                  onPropertyChange={(key, value) => {
                    const actions = planPropertyChange(store.graph, selectedNode.nodeId, key, value);
                    store.dispatch(actions.length === 1 ? actions[0] : { type: 'APPLY_BATCH', actions });
                  }}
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
              {hasInspectorContent && (
                <>
                  <ValidationPanel issues={issues} onIssueClick={(issue) => issue.nodeId && setSelectedNodeId(issue.nodeId)} />
                  <SimulationPanel result={simulationResult} onRun={handleRunSimulation} />
                </>
              )}
            </div>
          }
          assistant={
            <AuthorOnlyChatPanel
              client={chatClient}
              graphJson={graphJson}
              graph={store.graph}
              nodeTypes={nodeTypes ?? new Map()}
              onApplyBatch={handleApplyAiBatch}
              workflowId={workflowId.trim()}
              projectId={selectedProjectId}
              currentUserId={session?.userId ?? null}
            />
          }
        />
      )}

      </div>

      {isPaletteOpen && (
        <NodePaletteDialog
          nodeTypes={nodeTypes ?? new Map()}
          onAddNode={handleAddNode}
          catalogStatus={catalog.status}
          catalogErrorMessage={catalog.status === 'error' ? catalog.message : undefined}
          onClose={() => setIsPaletteOpen(false)}
        />
      )}
    </div>
  );
}
