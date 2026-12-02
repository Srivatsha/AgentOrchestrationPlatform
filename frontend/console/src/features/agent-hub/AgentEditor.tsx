/**
 * File: AgentEditor.tsx
 * Added 2026-11-13 (build-library-console). The Agent Hub's agent detail and editor. It shows the agent's owner,
 * project, status and where it is used, edits the working copy (the draft, or a copy of the latest version that
 * becomes the next draft on save): instructions, model alias, the tool allow-list (Published, non-archived tool
 * versions only), the loop limits and the two tool-call caps. It lists the version history, compares any two
 * versions (a line diff of the instructions plus a field diff), saves a draft, publishes it, and archives the agent.
 *
 * Publish sends the draft's row version as `If-Match`. A 409 that means "changed since you looked" offers Reload;
 * a maker-checker 409 is shown as the server worded it (a different person must publish); 428 and 400 are explained.
 * The tenant tool-call maximum is read ONLY for a tenant administrator (the route is admin-only); other callers
 * never trigger the request, so there is no 403 noise. Inputs are disabled without `agents.manage`, and Publish and
 * Archive are hidden without `agents.publish` and `agents.manage`; the server re-checks all of it.
 * Updated 2026-11-18 (build-agent-contracts): the working copy also edits the optional Input schema and Output schema (a
 * property-list form plus a JSON editor, `SchemaEditor`), checked for JSON syntax before save; a server AGENT_SCHEMA_INVALID
 * is shown with each problem's path under its schema. A "Version contract" block shows any version's schemas read-only, and
 * the comparison adds line diffs of both schemas.
 * Updated 2026-11-20 (build-console-polish, owner: "its not simple enough"): the page is short sections in tabs (Basics,
 * Instructions, Input and output, Tools, Limits, Advanced) under ONE status line ("Published v1 · your changes become v2 when
 * you save", "Draft v2 · waiting for approval by someone else"), with a sticky Save draft / Publish bar whose buttons have real
 * enabled, disabled-with-reason and busy states. Schemas are a field list (every starter template opens in it); the same schema
 * as JSON text sits under Advanced. Version history, comparison, the per-version schemas and where-used are collapsed sections.
 * Updated 2026-11-20 (owner, polish, revision 1): the editor is a flex column that fills the page area: the back link and notices on
 * top, ONE scrolling EditorBody (header, status, tabs, panels, collapsed sections), and the compact action bar as the last non-sticky
 * child below it, so the bar reserves its own space and never covers content (layout contract in StickyActionBar.tsx).
 * Every permission check, the maker-checker handling, the publish confirmation and the archive confirmation are unchanged.
 * Updated 2026-11-20 (QA fixes, build-console-polish): a half-saved Save (rename or draft only) says what was saved plus the error and reloads;
 * the primary button reads "Save changes" for a rename alone; the info line says a second person is needed only when a tool writes data or uses a credential;
 * the Publish and Archive dialogs use the current name.
 * Updated 2026-11-20 (owner redesign, build-console-polish): the agent is its own page. A breadcrumb (Agent Hub / Agents / name) replaces
 * the hub tabs and the back link; ONE white header holds the title, a status chip, a one-line subtitle, the actions (Archive, Save draft,
 * Publish, with their real enabled, disabled-with-reason and busy states) and the section tabs attached underneath as underline tabs. The
 * floating action bar and the green status banner are gone: a quiet info line says what saving does. The body is two columns: the
 * section card, and a Details card (agent id, project, owner, published version, used by, a link to the version history). The page
 * scrolls normally. Name and Description are editable in Basics; saving them calls PATCH /api/v1/agents/{id} (rename first, then the
 * draft; one combined error list). A rename takes effect immediately and is not versioned, so it never needs a publish.
 * Updated 2026-11-25 (build-starter-agents phase 2, revision 2): a publish refused with TOOLS_NOT_PUBLISHED or TOOLS_NOT_IN_DRAFT shows the server's
 * message and each named tool as a link to the tool. When the agent detail lists intended tools (from a template) that are now Published but not in
 * the draft, the draft's tool selection is pre-filled with them (once, after the pinned tools' names are known) and a note says to save to keep them.
 * Updated 2026-12-02 (build-capabilities-17d): a "Capabilities and tools" tab (CapabilitiesTab) edits the version's declared capabilities in the working copy;
 * Save draft sends them with the draft (the server REPLACES a draft's declarations on every save, so they are always sent when there are any or there were any),
 * a refused capability is shown on that tab beside its row and field, and "Replace with a capability" swaps an older style tool for a capability in the draft only.
 */
import { Link, useSearchParams } from 'react-router-dom';
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError, type ApiErrorItem } from '@/shared/api/errors';
import { SchemaEditor, SchemaJsonField, type SchemaProblem } from '@/shared/schema/SchemaEditor';
import { schemaTextProblem } from '@/shared/schema/schemaForm';
import type { AgentDetail, AgentDraftInput, AgentToolCallSettings, AgentVersionDefinition } from '@/shared/api/IAgentCatalogClient';
import type { AgentCapability } from '@/shared/api/ICapabilityTypesClient';
import type { ToolVersionDefinition } from '@/shared/api/IToolCatalogClient';
import { Alert, Breadcrumbs, Button, CollapsibleSection, DetailPageLayout, DetailsCard, GuardedButton, ReadOnlyNote, Section, publishBlockedReason, saveBlockedReason, versionChip, type BreadcrumbItem, type TabDef } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { IconAgentHub } from '@/shared/ui/icons';
import { HubLoadNotice, ProjectCell, StatusPill } from './HubParts';
import { CapabilitiesTab } from './capabilities/CapabilitiesTab';
import { AgentUsagePanel } from './UsagePanels';
import { DiffText, FieldChangeList, VersionCompare } from './VersionCompare';
import { EXTRACTOR_INPUT, EXTRACTOR_OUTPUT, VALIDATOR_INPUT, VALIDATOR_OUTPUT } from './schemaExamples';
import { agentFieldChanges, diffLines, schemaDiff } from './versionDiff';
import { describeCatalogFailure, publishWarningText, type CatalogFailure } from './publishErrors';
import { useAgentHubAccess } from './useAgentHubAccess';
import { useHubLoad } from './useHubLoad';

/** The editable text form of an agent's working copy (numbers are text while typing). */
interface AgentForm {
  /** The agent's name (renamed through PATCH, not versioned). */
  name: string;
  /** The agent's description (edited through PATCH, not versioned). */
  description: string;
  instructions: string;
  modelAlias: string;
  maxIterations: string;
  maxContextTokens: string;
  perResponse: string;
  perNode: string;
  toolVersionIds: string[];
  /** The input schema as JSON text; empty means none (the agent takes plain text). */
  inputSchema: string;
  /** The output (result) schema as JSON text; empty means none (the agent answers plain text). */
  outputSchema: string;
  /** The capabilities the version may use (names and ids only). */
  capabilities: AgentCapability[];
}

/** Starting values for an agent with no version yet (inside the server's limits). */
const DEFAULT_FORM: AgentForm = { name: '', description: '', instructions: '', modelAlias: '', maxIterations: '10', maxContextTokens: '8000', perResponse: '8', perNode: '32', toolVersionIds: [], inputSchema: '', outputSchema: '', capabilities: [] };

/**
 * Builds the form from a version and the agent's identity.
 * @param v The version to copy, or undefined for a brand-new agent.
 * @param agent The agent, for its name and description (they belong to the agent, not to a version).
 * @returns The form values.
 */
function formFrom(v: AgentVersionDefinition | undefined, agent: { name: string; description: string | null }): AgentForm {
  const identity = { name: agent.name, description: agent.description ?? '' };
  if (!v) return { ...DEFAULT_FORM, ...identity };
  return {
    ...identity,
    instructions: v.systemInstructions,
    modelAlias: v.modelAlias ?? '',
    maxIterations: String(v.maxIterations),
    maxContextTokens: String(v.maxContextTokens),
    perResponse: String(v.maxToolCallsPerResponse),
    perNode: String(v.maxToolCallsPerNode),
    toolVersionIds: [...v.toolVersionIds],
    inputSchema: v.inputSchemaJson ?? '',
    outputSchema: v.outputSchemaJson ?? '',
    capabilities: (v.capabilities ?? []).map((c) => ({ capabilityKey: c.capabilityKey, connectionId: c.connectionId ?? null, allowedOperations: [...c.allowedOperations], secureTextAssetName: c.secureTextAssetName ?? null })),
  };
}

/** The element id of the version history section, so the Details card can open and scroll to it. */
const HISTORY_ID = 'agent-version-history';

/** The longest name and description the server accepts. */
const NAME_MAX = 200;
const DESCRIPTION_MAX = 1000;

/**
 * Checks the name and description before a rename.
 * @param f The form.
 * @returns The problems; empty when they can be saved. The server re-checks.
 */
function validateIdentity(f: AgentForm): string[] {
  const problems: string[] = [];
  if (f.name.trim() === '') problems.push('Name is required.');
  else if (f.name.trim().length > NAME_MAX) problems.push(`Name must be ${NAME_MAX} characters or fewer.`);
  if (f.description.length > DESCRIPTION_MAX) problems.push(`Description must be ${DESCRIPTION_MAX} characters or fewer.`);
  return problems;
}

/**
 * The draft fields of the form (everything except the name and description), as one comparable value.
 * @param f The form.
 * @returns The form without its identity fields, so "draft changed" and "name changed" are told apart.
 */
function definitionOf(f: AgentForm): Omit<AgentForm, 'name' | 'description'> {
  const { name: _name, description: _description, ...rest } = f;
  return rest;
}

/**
 * Checks the draft fields against the server's ranges so the user hears about a problem before a round trip.
 * @param f The form.
 * @returns A list of problems; empty when the draft can be saved. The server re-checks everything.
 */
function validateForm(f: AgentForm): string[] {
  const problems: string[] = [];
  const int = (s: string) => (/^\d+$/.test(s.trim()) ? Number(s) : Number.NaN);
  if (f.instructions.trim() === '') problems.push('Instructions are required.');
  if (!(int(f.maxIterations) >= 1)) problems.push('Max iterations must be a whole number of at least 1.');
  if (!(int(f.maxContextTokens) >= 1)) problems.push('Max context tokens must be a whole number of at least 1.');
  const r = int(f.perResponse);
  const n = int(f.perNode);
  if (!(r >= 1 && r <= 64)) problems.push('Tool calls per response must be a whole number from 1 to 64.');
  if (!(n >= 1 && n <= 1000)) problems.push('Tool calls per run step must be a whole number from 1 to 1000.');
  else if (r > n) problems.push('Tool calls per run step must be at least the per-response value.');
  const inputProblem = schemaTextProblem(f.inputSchema, true);
  if (inputProblem) problems.push(`Input schema: ${inputProblem}`);
  const outputProblem = schemaTextProblem(f.outputSchema, false);
  if (outputProblem) problems.push(`Output schema: ${outputProblem}`);
  return problems;
}

/**
 * Converts the form to the save-draft payload.
 * @param f A form that passed `validateForm`.
 * @param hadCapabilities True when the version this working copy started from declared capabilities.
 * @returns The draft input; an empty model alias becomes null (the default route). The capabilities are sent whenever there are any, or there were any
 * (the server replaces a draft's declarations on every save, so an empty list is how the last one is removed); an agent that never had any sends none, as before.
 */
function toDraft(f: AgentForm, hadCapabilities = false): AgentDraftInput {
  const withCapabilities = f.capabilities.length > 0 || hadCapabilities ? { capabilities: f.capabilities.map((c) => ({ capabilityKey: c.capabilityKey, connectionId: c.connectionId, allowedOperations: c.allowedOperations, secureTextAssetName: c.secureTextAssetName ?? null })) } : {};
  return {
    ...withCapabilities,
    systemInstructions: f.instructions,
    modelAlias: f.modelAlias.trim() === '' ? null : f.modelAlias.trim(),
    maxIterations: Number(f.maxIterations),
    maxContextTokens: Number(f.maxContextTokens),
    toolVersionIds: f.toolVersionIds,
    maxToolCallsPerResponse: Number(f.perResponse),
    maxToolCallsPerNode: Number(f.perNode),
    inputSchemaJson: f.inputSchema.trim() === '' ? null : f.inputSchema,
    outputSchemaJson: f.outputSchema.trim() === '' ? null : f.outputSchema,
  };
}

/**
 * Splits the server's AGENT_SCHEMA_INVALID problems by the schema they name.
 * @param errors The problems of an ApiError (path starts with InputSchemaJson or OutputSchemaJson).
 * @returns The input problems, the output problems, and any others (for the general alert). Paths are shown without that prefix, as `$` or `$.properties.x`.
 */
export function splitSchemaErrors(errors: readonly { code: string; path: string; message: string }[]): { input: SchemaProblem[]; output: SchemaProblem[]; other: SchemaProblem[] } {
  const out = { input: [] as SchemaProblem[], output: [] as SchemaProblem[], other: [] as SchemaProblem[] };
  for (const e of errors) {
    if (e.path.startsWith('InputSchemaJson')) out.input.push({ ...e, path: `$${e.path.slice('InputSchemaJson'.length)}` });
    else if (e.path.startsWith('OutputSchemaJson')) out.output.push({ ...e, path: `$${e.path.slice('OutputSchemaJson'.length)}` });
    else out.other.push(e);
  }
  return out;
}

/** The linked breadcrumb steps: Agent Hub / Agents. Both go back to the agents list (the page's own URL minus `?agent=`). */
function agentCrumbs(params: URLSearchParams): BreadcrumbItem[] {
  const next = new URLSearchParams(params);
  next.delete('agent');
  const to = { search: next.toString() ? `?${next.toString()}` : '' };
  return [
    { label: 'Agent Hub', to, icon: <IconAgentHub size={16} /> },
    { label: 'Agents', to },
  ];
}

/** The breadcrumb shown while the agent is still loading: Agent Hub / Agents / (name when known). */
function Crumbs({ name }: { name: string | null }) {
  const [params] = useSearchParams();
  return <Breadcrumbs items={agentCrumbs(params)} current={name} />;
}

/**
 * The agent editor page: it IS the page while an agent is open (no hub tabs or page header above it).
 * @param props The agent to edit and the callback that returns to the list (used after Archive).
 * @returns Loading, error or forbidden notices under a breadcrumb, or the full page: header, tabs and two-column body.
 * @remarks
 * Steps:
 * 1. Load the agent with every version (drafts included).
 * 2. Hold the success notice and the last failure here, so they survive the reload that follows a save or a 409; they are handed to the body to show above the form.
 * 3. Until the agent is loaded show the breadcrumb and the load notice; then render the body keyed by what the server holds, so a reload resets it to the truth. While a reload runs the previous agent stays on screen.
 */
export function AgentEditor({ agentId, onBack }: { agentId: string; onBack(): void }) {
  const { agentAuthoringClient } = useClients();
  const { state, reload } = useHubLoad(() => agentAuthoringClient.getAgentDetail(agentId), [agentAuthoringClient, agentId]);
  const [notice, setNotice] = useState<string | null>(null);
  const [warnings, setWarnings] = useState<string[]>([]);
  const [failure, setFailure] = useState<CatalogFailure | null>(null);
  const lastData = useRef<AgentDetail | null>(null);

  const notices = (
    <>
      {notice && <Alert tone="success">{notice}</Alert>}
      {warnings.length > 0 && (
        <Alert tone="warning" title="Published, with a warning">
          <ul className="list-disc pl-5" data-testid="publish-warnings">
            {warnings.map((w) => (
              <li key={w}>{w}</li>
            ))}
          </ul>
        </Alert>
      )}
      {failure && (
        <Alert tone="danger" title="Not done">
          <span>{failure.message}</span>
          {failure.tools && failure.tools.length > 0 && (
            <ul className="mt-1 list-disc pl-5" data-testid="failure-tools">
              {failure.tools.map((t) => (
                <li key={t.toolId}>
                  <Link className="underline" to={`/agent-hub?tab=tools&tool=${encodeURIComponent(t.toolId)}`}>
                    {t.name}
                  </Link>
                </li>
              ))}
            </ul>
          )}
          {failure.details && failure.details.length > 1 && (
            <ul className="mt-1 list-disc pl-5" data-testid="save-failures">
              {failure.details.map((d) => (
                <li key={d}>{d}</li>
              ))}
            </ul>
          )}
          {failure.reload && (
            <Button
              size="sm"
              className="ml-2"
              onClick={() => {
                setFailure(null);
                reload();
              }}
            >
              Reload
            </Button>
          )}
        </Alert>
      )}
    </>
  );

  // While a reload is in flight keep showing the agent that was loaded (no flash of an empty page after a save); an error replaces it.
  const data = state.status === 'ready' ? state.data : state.status === 'loading' && lastData.current?.agent.agentId === agentId ? lastData.current : null;
  lastData.current = data;
  if (!data) {
    return (
      <div className="flex flex-col gap-4">
        <Crumbs name={null} />
        {notices}
        <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="this agent" onRetry={reload} />
      </div>
    );
  }
  return (
    <AgentFormBody
      key={`${data.versions.map((v) => `${v.agentVersionId}:${v.rowVersion}:${v.status}`).join('|')}:${data.agent.isArchived}`}
      detail={data}
      notices={notices}
      onChanged={(message, publishWarnings) => {
        setFailure(null);
        setNotice(message);
        setWarnings(publishWarnings ?? []);
        reload();
      }}
      onFailure={(f) => {
        setNotice(null);
        setWarnings([]);
        setFailure(f);
      }}
      onPartial={(f) => {
        setNotice(null);
        setWarnings([]);
        setFailure(f);
        reload();
      }}
      onArchived={onBack}
    />
  );
}

/**
 * The editable part of the agent page for one loaded snapshot.
 * @param props The loaded detail and the callbacks that report outcomes to the page.
 * @returns The white header (breadcrumb, title, chip, actions, tabs), then the section card with the Details card beside it, version history, comparison and where-used.
 * @remarks
 * Steps:
 * 1. Choose the working copy: the draft if any, else the latest version, as the form's starting values.
 * 2. Resolve each pinned tool version to a name through the tool client (and list pickable tools: Published, not archived).
 * 3. Only for a tenant administrator, read the tenant maximum for the caps hint; a failure just hides the hint.
 * 4. Save validates, then renames (PATCH) when the name or description changed, then PUTs the draft when its fields changed; both failures are reported together. Publish is offered only when a draft exists and the form is unchanged, and asks for confirmation first.
 * 5. Archive asks for confirmation in a danger dialog, then returns to the list.
 */
function AgentFormBody({ detail, notices, onChanged, onFailure, onPartial, onArchived }: { detail: AgentDetail; notices: ReactNode; onChanged(message: string, warnings?: string[]): void; onFailure(f: CatalogFailure): void; onPartial(f: CatalogFailure): void; onArchived(): void }) {
  const { agentAuthoringClient, toolCatalogClient } = useClients();
  const [params] = useSearchParams();
  const access = useAgentHubAccess();
  const { agent } = detail;
  const versions = useMemo(() => [...detail.versions].sort((a, b) => b.versionNumber - a.versionNumber), [detail.versions]);
  const draft = versions.find((v) => v.status === 'Draft');
  const latestPublished = versions.find((v) => v.status === 'Published');
  const working = draft ?? versions[0];
  const initial = useMemo(() => formFrom(working, agent), [working, agent]);
  const [form, setForm] = useState<AgentForm>(initial);
  /** The name and description the server holds now: moves when a rename succeeds even if the draft save then fails. */
  const [base, setBase] = useState({ name: agent.name, description: agent.description ?? '' });
  /** How many distinct workflows pin this agent, once the where-used read (made by the collapsed section) has succeeded; null until then. */
  const [usage, setUsage] = useState<{ count: number; truncated: boolean } | null>(null);
  const onUsageCount = useCallback((count: number, truncated: boolean) => setUsage({ count, truncated }), []);
  const [action, setAction] = useState<'save' | 'publish' | 'archive' | null>(null);
  const busy = action !== null;
  const [tab, setTab] = useState('basics');
  const [waitingForOther, setWaitingForOther] = useState(false);
  const [confirmPublish, setConfirmPublish] = useState(false);
  const [confirmArchive, setConfirmArchive] = useState(false);
  const [toolNames, setToolNames] = useState<Map<string, ToolVersionDefinition>>(new Map());
  const [pickable, setPickable] = useState<{ toolId: string; name: string; versionId: string; versionNumber: number }[]>([]);
  const [tenantMax, setTenantMax] = useState<AgentToolCallSettings | null>(null);
  const [showProblems, setShowProblems] = useState(false);
  /** Problems the two field lists report about their own rows (repeated or reserved names, limits that are not numbers); they block Save like any other problem. */
  const [rowIssues, setRowIssues] = useState<{ input: string[]; output: string[] }>({ input: [], output: [] });
  const [schemaErrors, setSchemaErrors] = useState<{ input: SchemaProblem[]; output: SchemaProblem[] }>({ input: [], output: [] });
  /** Problems the last refused save listed for the capabilities (paths `capabilities[n]...`); cleared by the next change to them. */
  const [capabilityErrors, setCapabilityErrors] = useState<ApiErrorItem[]>([]);
  const [detailVersionId, setDetailVersionId] = useState<string | null>(null);

  const detailVersion = versions.find((v) => v.agentVersionId === detailVersionId) ?? versions[0];
  const readOnly = !access.canEditAgent || agent.isArchived;
  const identityDirty = form.name !== base.name || form.description !== base.description;
  const definitionDirty = JSON.stringify(definitionOf(form)) !== JSON.stringify(definitionOf(initial));
  const dirty = identityDirty || definitionDirty;
  // A rename alone does not need the draft to be valid, so draft problems count only when the draft fields changed.
  const problems = [...(identityDirty ? validateIdentity(form) : []), ...(definitionDirty ? [...validateForm(form), ...rowIssues.input.map((p) => `Input schema: ${p}`), ...rowIssues.output.map((p) => `Output schema: ${p}`)] : [])];

  useEffect(() => {
    let cancelled = false;
    toolCatalogClient
      .listTools({})
      .then((tools) => {
        if (cancelled) return;
        setPickable(tools.filter((t) => t.latestPublishedVersionId && t.latestPublishedVersionNumber !== null && !t.isArchived).map((t) => ({ toolId: t.toolId, name: t.name, versionId: t.latestPublishedVersionId as string, versionNumber: t.latestPublishedVersionNumber as number })));
      })
      .catch(() => {
        if (!cancelled) setPickable([]);
      });
    return () => {
      cancelled = true;
    };
  }, [toolCatalogClient]);

  // Name every pinned tool version (the working copy's and any a comparison needs), once each.
  const wanted = useMemo(() => [...new Set(versions.flatMap((v) => v.toolVersionIds).concat(form.toolVersionIds))], [versions, form.toolVersionIds]);
  const requested = useRef(new Set<string>());
  useEffect(() => {
    for (const id of wanted) {
      const key = id.toLowerCase();
      if (requested.current.has(key)) continue;
      requested.current.add(key);
      toolCatalogClient
        .getToolVersion(id)
        .then((tv) => setToolNames((prev) => new Map(prev).set(key, tv)))
        .catch(() => undefined);
    }
  }, [wanted, toolCatalogClient]);

  // The tenant maximum is admin-only on the server: other callers never send this request.
  useEffect(() => {
    if (!access.isTenantAdmin) return undefined;
    let cancelled = false;
    agentAuthoringClient
      .getToolCallSettings()
      .then((s) => {
        if (!cancelled) setTenantMax(s);
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [access.isTenantAdmin, agentAuthoringClient]);

  // The template's intended tools that are Published now but not in the draft are added to the selection once (the user saves to keep them).
  const preselectDone = useRef(false);
  const [addedNote, setAddedNote] = useState(false);
  useEffect(() => {
    if (preselectDone.current || readOnly || !draft) return;
    const candidates = (detail.intendedTools ?? []).filter((t) => t.latestStatus === 'Published' && t.latestPublishedVersionId);
    if (candidates.length === 0) {
      preselectDone.current = true;
      return;
    }
    // Wait until every pinned version is named, so a tool already pinned at an older version is not added twice.
    if (!draft.toolVersionIds.every((id) => toolNames.has(id.toLowerCase()))) return;
    preselectDone.current = true;
    const pinned = new Set(draft.toolVersionIds.map((id) => (toolNames.get(id.toLowerCase())?.toolId ?? '').toLowerCase()));
    const toAdd = candidates.filter((t) => !pinned.has(t.toolId.toLowerCase()));
    if (toAdd.length === 0) return;
    setForm((f) => ({ ...f, toolVersionIds: [...f.toolVersionIds, ...toAdd.map((t) => t.latestPublishedVersionId as string).filter((id) => !f.toolVersionIds.includes(id))] }));
    setAddedNote(true);
  }, [detail.intendedTools, draft, readOnly, toolNames]);

  /** Names a tool version for lists and diffs; the id itself while it is not resolved. */
  const toolLabel = (id: string): string => {
    const tv = toolNames.get(id.toLowerCase());
    return tv ? `${tv.toolName} v${tv.versionNumber}${tv.isArchived ? ' (archived)' : ''}` : id;
  };

  /**
   * Saves what changed: the name and description (rename), then the draft fields; reports success or ONE combined failure to the page.
   * @remarks
   * Steps:
   * 1. Show the problems and stop when the changed parts do not validate.
   * 2. When the name or description changed, PATCH them (trimmed name). On success remember them as the server's values; on failure keep the message.
   * 3. When the draft fields changed, PUT the draft. A schema refusal opens Input and output with the problems under their schema; any other failure keeps its message.
   * 4. Two failures are reported together as a list. One failure after the other part was saved says both ("Name and description saved." or "Draft saved." plus the error) and reloads the agent. Otherwise say exactly what was saved. A rename takes effect immediately and is not versioned.
   */
  async function save() {
    setShowProblems(true);
    if (problems.length > 0) return;
    setAction('save');
    setSchemaErrors({ input: [], output: [] });
    setCapabilityErrors([]);
    const errors: string[] = [];
    let reloadAdvised = false;
    let renamed = false;
    let drafted = false;
    try {
      if (identityDirty) {
        try {
          const name = form.name.trim();
          await agentAuthoringClient.renameAgent(agent.agentId, { name, description: form.description });
          setBase({ name, description: form.description });
          setForm((f) => ({ ...f, name }));
          renamed = true;
        } catch (e) {
          const failed = describeCatalogFailure(e, 'rename this agent');
          errors.push(failed.message);
          reloadAdvised = reloadAdvised || failed.reload;
        }
      }
      if (definitionDirty) {
        try {
          await agentAuthoringClient.saveAgentDraft(agent.agentId, toDraft(form, (working?.capabilities ?? []).length > 0));
          drafted = true;
        } catch (e) {
          if (e instanceof ApiError && e.code === 'AGENT_SCHEMA_INVALID') {
            // The server lists each schema problem with its path: show them under the schema they belong to.
            const split = splitSchemaErrors(e.errors);
            setSchemaErrors({ input: split.input, output: split.output });
            setTab('io');
            errors.push(`A schema was not accepted, so nothing was saved. See the problems under the schema editors.${split.other.length > 0 ? ` ${split.other.map((o) => o.message).join(' ')}` : ''}`);
          } else if (e instanceof ApiError && e.errors.some((x) => x.path.startsWith('capabilities['))) {
            // A capability was refused: nothing was saved. Show each problem beside its row and field on the Capabilities and tools tab.
            setCapabilityErrors(e.errors.filter((x) => x.path.startsWith('capabilities[')));
            setTab('capabilities');
            errors.push('A capability was not accepted, so nothing was saved. See the problems on the Capabilities and tools tab.');
          } else {
            const failed = describeCatalogFailure(e, 'save this draft');
            errors.push(failed.message);
            reloadAdvised = reloadAdvised || failed.reload;
          }
        }
      }
      if (errors.length === 1 && renamed) {
        // Only the draft failed: say what WAS saved, and reload so the new name and row versions are the page's truth.
        onPartial({ kind: 'validation', message: `Name and description saved. ${errors[0]}`, reload: false });
      } else if (errors.length === 1 && drafted) {
        // Only the rename failed: the draft is saved, so reload to pick up its new version and row version.
        onPartial({ kind: 'validation', message: `Draft saved. ${errors[0]}`, reload: false });
      } else if (errors.length > 0) {
        onFailure({ kind: 'validation', message: errors.length === 1 ? errors[0] : 'Some changes were not saved.', details: errors, reload: reloadAdvised });
      } else if (renamed && drafted) {
        onChanged('Draft saved. The name and description were saved too, and the new name is already in use.');
      } else if (renamed) {
        onChanged('Name and description saved. A rename takes effect immediately and does not start a new version.');
      } else {
        onChanged('Draft saved.');
      }
    } finally {
      setAction(null);
    }
  }

  /** Publishes the draft with the row version this page loaded. */
  async function publish() {
    if (!draft) return;
    setConfirmPublish(false);
    setAction('publish');
    setWaitingForOther(false);
    try {
      const result = await agentAuthoringClient.publishAgentVersion(draft.agentVersionId, draft.rowVersion);
      onChanged(`Version ${draft.versionNumber} is published and can no longer be changed. Your next change starts version ${draft.versionNumber + 1}.`, (result?.warnings ?? []).map(publishWarningText));
    } catch (e) {
      const failed = describeCatalogFailure(e, 'publish this version');
      // The server said a different person must publish: the status line shows the draft waiting for that person.
      if (failed.kind === 'maker-checker') setWaitingForOther(true);
      onFailure(failed);
    } finally {
      setAction(null);
    }
  }

  /** Archives the agent, then leaves the editor. */
  async function archive() {
    setAction('archive');
    try {
      await agentAuthoringClient.archiveAgent(agent.agentId);
      setConfirmArchive(false);
      onArchived();
    } catch (e) {
      setConfirmArchive(false);
      onFailure(describeCatalogFailure(e, 'archive this agent'));
    } finally {
      setAction(null);
    }
  }

  const set = <K extends keyof AgentForm>(key: K, value: AgentForm[K]) => setForm((f) => ({ ...f, [key]: value }));
  const pinnedToolIds = new Set(form.toolVersionIds.map((id) => toolNames.get(id.toLowerCase())?.toolId).filter(Boolean));
  const addable = pickable.filter((t) => !pinnedToolIds.has(t.toolId) && !form.toolVersionIds.some((id) => id.toLowerCase() === t.versionId.toLowerCase()));

  const chip = versionChip({ published: latestPublished?.versionNumber ?? null, draft: draft?.versionNumber ?? null, dirty, archived: agent.isArchived, canEdit: !readOnly, canPublish: access.canPublishAgent, waitingForOther });
  const nextVersion = draft ? draft.versionNumber : (versions[0]?.versionNumber ?? 0) + 1;
  const canArchiveNow = access.canArchiveAgent && !agent.isArchived;
  const canPublishNow = access.canPublishAgent && !agent.isArchived;
  const projectLabel = agent.projectName ?? (agent.projectId ? 'a project you are not in' : 'Tenant-wide');
  const subtitle = [base.description, `Project ${projectLabel}`, `Owner ${agent.ownerDisplayName ?? 'Unknown'}`].filter(Boolean).join(' · ');
  const tabs: TabDef[] = [
    { id: 'basics', label: 'Basics' },
    { id: 'instructions', label: 'Instructions' },
    { id: 'io', label: 'Input and output' },
    { id: 'tools', label: 'Tools', count: form.toolVersionIds.length },
    { id: 'capabilities', label: 'Capabilities and tools', count: form.capabilities.length || undefined },
    { id: 'limits', label: 'Limits' },
    { id: 'advanced', label: 'Advanced' },
  ];
  /** Shows a panel only when its tab is selected; hidden panels stay in the page so nothing typed is lost. */
  const panel = (id: string, label: string, body: ReactNode) => (
    <div key={id} role="tabpanel" aria-label={`${label} section`} hidden={tab !== id} className={tab === id ? 'flex flex-col gap-4' : 'hidden'}>
      {body}
    </div>
  );

  /** The one quiet line under the header: what saving does (never a claim the API does not keep), or why the page is read-only. */
  let infoText: string;
  if (agent.isArchived) infoText = 'This agent is archived. Its published versions can still be read, but it can no longer be edited or published.';
  else if (!access.canEditAgent) infoText = 'You can view this agent, but changing it needs permission to manage agents.';
  else if (identityDirty && !definitionDirty) infoText = "Renaming takes effect immediately and keeps the agent's ID. It does not start a new version, and your draft is not changed.";
  else infoText = `Changes are saved as version ${nextVersion}. ${access.canPublishAgent ? 'Publishing needs a second person when a tool writes data or uses a credential.' : 'Someone with permission to publish makes it live.'}`;

  /** Opens the collapsed version history and scrolls to it (the Details card's link). */
  function openHistory() {
    const section = document.getElementById(HISTORY_ID);
    const details = section?.querySelector('details');
    if (details) details.open = true;
    section?.scrollIntoView?.({ behavior: 'smooth', block: 'start' });
  }

  const actions = (
    <>
      {canArchiveNow && (
        <Button variant="ghost" aria-label="Archive agent" disabled={busy} onClick={() => setConfirmArchive(true)}>
          Archive
        </Button>
      )}
      {!readOnly && (
        <GuardedButton variant="secondary" reasonDisplay="hidden" busy={action === 'save'} busyLabel="Saving..." disabled={busy} disabledReason={saveBlockedReason(dirty)} onClick={() => void save()}>
          {identityDirty && !definitionDirty ? 'Save changes' : 'Save draft'}
        </GuardedButton>
      )}
      {canPublishNow && (
        <GuardedButton
          variant="primary"
          reasonDisplay="hidden"
          aria-label={draft ? `Publish version ${draft.versionNumber}` : undefined}
          busy={action === 'publish'}
          busyLabel="Publishing..."
          disabled={busy}
          disabledReason={publishBlockedReason(draft !== undefined, dirty)}
          onClick={() => setConfirmPublish(true)}
        >
          Publish
        </GuardedButton>
      )}
    </>
  );

  const detailsCard = (
    <DetailsCard
      facts={[
        { label: 'Agent ID', value: agent.agentId, mono: true, note: 'never changes' },
        { label: 'Project', value: <ProjectCell name={agent.projectName} projectId={agent.projectId} /> },
        { label: 'Owner', value: agent.ownerDisplayName ?? 'Unknown' },
        ...(latestPublished
          ? [{ label: 'Published version', value: `v${latestPublished.versionNumber}${latestPublished.publishedAt ? ` · ${new Date(latestPublished.publishedAt).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' })}` : ''}` }]
          : []),
        ...(usage ? [{ label: 'Used by', value: `${usage.count}${usage.truncated ? '+' : ''} ${usage.count === 1 && !usage.truncated ? 'workflow' : 'workflows'}` }] : []),
      ]}
      footer={
        <button type="button" onClick={openHistory} className="cursor-pointer rounded-sm text-sm font-semibold text-accent-text hover:underline">
          {`Version history (${versions.length})`}
        </button>
      }
    />
  );

  const dialogs = (
    <>
      {confirmPublish && draft && (
        <ConfirmDialog title="Publish version" confirmLabel={`Publish version ${draft.versionNumber}`} busy={busy} onConfirm={() => void publish()} onCancel={() => setConfirmPublish(false)}>
          Publish version {draft.versionNumber} of <strong className="text-ink">{base.name}</strong>? A published version can never be changed. Workflows pin it by version, so publishing does not move any existing pin.
        </ConfirmDialog>
      )}
      {confirmArchive && (
        <ConfirmDialog title="Archive agent" confirmLabel="Archive" tone="danger" busy={busy} onConfirm={() => void archive()} onCancel={() => setConfirmArchive(false)}>
          Archive <strong className="text-ink">{base.name}</strong>? It disappears from the list and from the Studio picker. Its published versions stay readable by id, and workflows that pin one keep their pin.
        </ConfirmDialog>
      )}
    </>
  );

  return (
    <DetailPageLayout
      crumbs={agentCrumbs(params)}
      current={base.name}
      title={base.name}
      chip={chip}
      subtitle={subtitle}
      subtitleTitle={subtitle}
      actions={actions}
      actionsLabel="Agent actions"
      tabs={{ label: 'Agent sections', tabs, value: tab, onChange: setTab }}
      notices={notices}
      infoLine={infoText}
      infoTestId="agent-info-line"
      aboveBody={
        <>
          {addedNote && <Alert tone="info">Added the template&apos;s published tools: save to keep them.</Alert>}
          {showProblems && problems.length > 0 ? (
            <Alert tone="warning" title="Fix these first">
              <ul className="list-disc pl-5">
                {problems.map((p) => (
                  <li key={p}>{p}</li>
                ))}
              </ul>
            </Alert>
          ) : null}
        </>
      }
      details={detailsCard}
      overlays={dialogs}
    >
      <section aria-label="Working copy" className="flex flex-col gap-4">
        {panel(
          'basics',
          'Basics',
          <Section title="Basics" description="Who this agent is and which model it uses." headingLevel={2}>
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              {readOnly ? (
                <>
                  <div>
                    <dt className="field-label">Name</dt>
                    <dd className="text-sm">{agent.name}</dd>
                  </div>
                  <div>
                    <label className="field-label" htmlFor="agent-alias">
                      Model
                    </label>
                    <input id="agent-alias" className="field-input" value={form.modelAlias} placeholder="Default model" disabled onChange={(e) => set('modelAlias', e.target.value)} />
                    <p className="field-hint">Leave empty for the default. Other choices, such as standard, are set up under Models.</p>
                  </div>
                  <div className="sm:col-span-2">
                    <dt className="field-label">Description</dt>
                    <dd className="text-sm">{agent.description || <span className="text-ink-muted">None</span>}</dd>
                  </div>
                </>
              ) : (
                <>
                  <div>
                    <label className="field-label" htmlFor="agent-name">
                      Name
                    </label>
                    <input id="agent-name" className="field-input" value={form.name} aria-describedby="agent-name-note" onChange={(e) => set('name', e.target.value)} />
                    <p id="agent-name-note" className="field-hint">
                      Renaming keeps the agent&apos;s ID, so workflows that use it are not affected. It takes effect as soon as you save, without a new version.
                    </p>
                  </div>
                  <div>
                    <label className="field-label" htmlFor="agent-alias">
                      Model
                    </label>
                    <input id="agent-alias" className="field-input" value={form.modelAlias} placeholder="Default model" onChange={(e) => set('modelAlias', e.target.value)} />
                    <p className="field-hint">Leave empty for the default. Other choices, such as standard, are set up under Models.</p>
                  </div>
                  <div className="sm:col-span-2">
                    <label className="field-label" htmlFor="agent-description">
                      Description
                    </label>
                    <textarea id="agent-description" className="field-input" rows={3} value={form.description} onChange={(e) => set('description', e.target.value)} />
                  </div>
                </>
              )}
            </div>
          </Section>,
        )}
        {panel(
          'instructions',
          'Instructions',
          <Section title="Agent instructions" description="Tell the agent what to do and how to answer." headingLevel={2}>
            <div>
              <label className="field-label" htmlFor="agent-instructions">
                Instructions
              </label>
              <textarea id="agent-instructions" className="field-input font-mono" rows={14} value={form.instructions} disabled={readOnly} onChange={(e) => set('instructions', e.target.value)} />
            </div>
          </Section>,
        )}
        {panel(
          'io',
          'Input and output',
          <Section title="Input and output" description="Optional. Without these the agent takes plain text and answers plain text. They are frozen when you publish." headingLevel={2}>
            <SchemaEditor
              idPrefix="input-schema"
              label="Input schema"
              value={form.inputSchema}
              disabled={readOnly}
              requireObjectRoot
              jsonToggle={false}
              serverErrors={schemaErrors.input}
              onRowProblems={(p) => setRowIssues((r) => (r.input.join('|') === p.join('|') ? r : { ...r, input: p }))}
              onChange={(text) => {
                setSchemaErrors((s) => ({ ...s, input: [] }));
                set('inputSchema', text);
              }}
              hint="The fields a workflow step gives this agent."
              templates={[EXTRACTOR_INPUT, VALIDATOR_INPUT]}
            />
            <SchemaEditor
              idPrefix="output-schema"
              label="Output schema"
              value={form.outputSchema}
              disabled={readOnly}
              jsonToggle={false}
              serverErrors={schemaErrors.output}
              onRowProblems={(p) => setRowIssues((r) => (r.output.join('|') === p.join('|') ? r : { ...r, output: p }))}
              onChange={(text) => {
                setSchemaErrors((s) => ({ ...s, output: [] }));
                set('outputSchema', text);
              }}
              hint="The fields the agent answers with. An answer that does not match gets one retry, then the step fails."
              templates={[EXTRACTOR_OUTPUT, VALIDATOR_OUTPUT]}
            />
          </Section>,
        )}
        {panel(
          'tools',
          'Tools',
          <Section title="Tools" description="The tools this agent may call. Each is pinned at the version shown." headingLevel={2}>
            <fieldset className="flex flex-col gap-2" disabled={readOnly}>
              <legend className="field-label">Tools this agent may call</legend>
              {form.toolVersionIds.length === 0 ? (
                <p className="text-sm text-ink-soft">No tools. The agent can only reply with text.</p>
              ) : (
                <ul className="flex flex-col gap-1">
                  {form.toolVersionIds.map((id) => {
                    const tv = toolNames.get(id.toLowerCase());
                    return (
                      <li key={id} className="flex items-center justify-between gap-2 rounded-sm border border-line bg-surface px-2 py-1 text-sm">
                        <span>
                          {toolLabel(id)}
                          {tv && tv.status !== 'Published' && <span className="ml-2 text-xs text-warning">not Published</span>}
                          {tv?.isArchived && <span className="ml-2 text-xs text-warning">this tool is archived: publishing is refused</span>}
                        </span>
                        {!readOnly && (
                          <Button size="sm" variant="danger-text" aria-label={`Remove ${toolLabel(id)}`} onClick={() => set('toolVersionIds', form.toolVersionIds.filter((x) => x !== id))}>
                            Remove
                          </Button>
                        )}
                      </li>
                    );
                  })}
                </ul>
              )}
              {!readOnly && (
                <div className="max-w-md">
                  <label className="field-label" htmlFor="agent-add-tool">
                    Add a tool
                  </label>
                  <select
                    id="agent-add-tool"
                    className="field-input"
                    value=""
                    onChange={(e) => {
                      if (e.target.value) set('toolVersionIds', [...form.toolVersionIds, e.target.value]);
                    }}
                  >
                    <option value="">{addable.length === 0 ? 'No more Published tools to add' : 'Choose a Published tool version'}</option>
                    {addable.map((t) => (
                      <option key={t.versionId} value={t.versionId}>{`${t.name} v${t.versionNumber}`}</option>
                    ))}
                  </select>
                  <p className="field-hint">Only Published versions of tools that are not archived are offered.</p>
                </div>
              )}
            </fieldset>
          </Section>,
        )}
        {panel(
          'capabilities',
          'Capabilities and tools',
          tab !== 'capabilities' ? null : (
            <CapabilitiesTab
              capabilities={form.capabilities}
              readOnly={readOnly}
              agentProjectId={agent.projectId}
              tools={form.toolVersionIds.map((id) => ({ versionId: id, label: toolLabel(id), definition: toolNames.get(id.toLowerCase()) }))}
              serverErrors={capabilityErrors}
              onChange={(next) => {
                setCapabilityErrors([]);
                set('capabilities', next);
              }}
              onReplaceTool={(toolVersionId, capability) => {
                // Draft only: the capability goes in and the tool comes off the working copy. Saving the draft keeps both changes; nothing is published.
                setCapabilityErrors([]);
                setForm((f) => ({ ...f, capabilities: [...f.capabilities, capability], toolVersionIds: f.toolVersionIds.filter((x) => x !== toolVersionId) }));
              }}
            />
          ),
        )}
        {panel(
          'limits',
          'Limits',
          <Section title="Limits" description="How far one run of this agent may go." headingLevel={2}>
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              <div>
                <label className="field-label" htmlFor="agent-iterations">
                  Most steps per run
                </label>
                <input id="agent-iterations" className="field-input" inputMode="numeric" value={form.maxIterations} disabled={readOnly} onChange={(e) => set('maxIterations', e.target.value)} />
              </div>
              <div>
                <label className="field-label" htmlFor="agent-context">
                  Most context (tokens)
                </label>
                <input id="agent-context" className="field-input" inputMode="numeric" value={form.maxContextTokens} disabled={readOnly} onChange={(e) => set('maxContextTokens', e.target.value)} />
              </div>
            </div>
            <fieldset className="flex flex-col gap-2" disabled={readOnly}>
              <legend className="field-label">Tool-call limits</legend>
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div>
                  <label className="field-label" htmlFor="agent-cap-response">
                    Tool calls per response
                  </label>
                  <input id="agent-cap-response" className="field-input" inputMode="numeric" value={form.perResponse} onChange={(e) => set('perResponse', e.target.value)} />
                  {tenantMax && (
                    <p className="field-hint" data-testid="tenant-max-response">
                      {`Tenant maximum: ${tenantMax.maxToolCallsPerResponse}. A higher value is refused.`}
                    </p>
                  )}
                </div>
                <div>
                  <label className="field-label" htmlFor="agent-cap-node">
                    Tool calls per run step
                  </label>
                  <input id="agent-cap-node" className="field-input" inputMode="numeric" value={form.perNode} onChange={(e) => set('perNode', e.target.value)} />
                  {tenantMax && (
                    <p className="field-hint" data-testid="tenant-max-node">
                      {`Tenant maximum: ${tenantMax.maxToolCallsPerNode}. A higher value is refused.`}
                    </p>
                  )}
                </div>
              </div>
              <p className="text-xs text-ink-soft">A refused or unknown tool call still counts. So does handing back an answer with an output schema, so leave room for it.</p>
            </fieldset>
          </Section>,
        )}
        {panel(
          'advanced',
          'Advanced',
          <Section title="Advanced" description="The schemas as JSON text. It is the same schema as the field list, so you can switch freely." headingLevel={2}>
            <SchemaJsonField
              idPrefix="input-schema"
              label="Input schema"
              value={form.inputSchema}
              disabled={readOnly}
              onChange={(text) => {
                setSchemaErrors((s) => ({ ...s, input: [] }));
                set('inputSchema', text);
              }}
            />
            <SchemaJsonField
              idPrefix="output-schema"
              label="Output schema"
              value={form.outputSchema}
              disabled={readOnly}
              onChange={(text) => {
                setSchemaErrors((s) => ({ ...s, output: [] }));
                set('outputSchema', text);
              }}
            />
          </Section>,
        )}
      </section>

      <CollapsibleSection id={HISTORY_ID} title="Version history" label="Version history" summary={versions.length === 0 ? 'No versions yet' : `${versions.length} ${versions.length === 1 ? 'version' : 'versions'}`}>
        {versions.length === 0 ? (
          <p className="text-sm text-ink-soft">No versions yet. Save a draft to create version 1.</p>
        ) : (
          <div className="overflow-x-auto rounded-md border border-line bg-surface">
            <table className="data-table">
              <caption className="sr-only">Versions of this agent</caption>
              <thead>
                <tr>
                  <th scope="col">Version</th>
                  <th scope="col">Status</th>
                  <th scope="col">Model</th>
                  <th scope="col">Tools</th>
                  <th scope="col">Created</th>
                  <th scope="col">Published</th>
                </tr>
              </thead>
              <tbody>
                {versions.map((v) => (
                  <tr key={v.agentVersionId}>
                    <td className="tabular-nums">{`v${v.versionNumber}`}</td>
                    <td>
                      <StatusPill status={v.status === 'Published' ? 'Published' : 'Draft'} />
                    </td>
                    <td>{v.modelAlias ?? <span className="text-ink-muted">Default</span>}</td>
                    <td className="tabular-nums">{v.toolVersionIds.length}</td>
                    <td>{new Date(v.createdAt).toLocaleString()}</td>
                    <td>{v.publishedAt ? new Date(v.publishedAt).toLocaleString() : '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        <section aria-label="Compare versions" className="flex flex-col gap-3">
          <h4 className="font-display text-base font-semibold text-ink">Compare versions</h4>
          <VersionCompare versions={versions.map((v) => ({ id: v.agentVersionId, versionNumber: v.versionNumber, status: v.status }))}>
            {(fromId, toId) => {
              const from = versions.find((v) => v.agentVersionId === fromId);
              const to = versions.find((v) => v.agentVersionId === toId);
              if (!from || !to) return null;
              return (
                <div className="flex flex-col gap-3">
                  <h5 className="text-sm font-medium text-ink">Instructions</h5>
                  <DiffText label={`Instructions, version ${from.versionNumber} to version ${to.versionNumber}`} lines={diffLines(from.systemInstructions, to.systemInstructions)} />
                  <h5 className="text-sm font-medium text-ink">Input schema</h5>
                  <DiffText label={`Input schema, version ${from.versionNumber} to version ${to.versionNumber}`} lines={schemaDiff(from.inputSchemaJson, to.inputSchemaJson)} />
                  <h5 className="text-sm font-medium text-ink">Output schema</h5>
                  <DiffText label={`Output schema, version ${from.versionNumber} to version ${to.versionNumber}`} lines={schemaDiff(from.outputSchemaJson, to.outputSchemaJson)} />
                  <h5 className="text-sm font-medium text-ink">Other fields</h5>
                  <FieldChangeList changes={agentFieldChanges(from, to, toolLabel)} />
                </div>
              );
            }}
          </VersionCompare>
        </section>

        {versions.length > 0 && (
          <section aria-label="Version contract" className="flex flex-col gap-3">
            <h4 className="font-display text-base font-semibold text-ink">Input and output of a version</h4>
            <div className="max-w-xs">
              <label className="field-label" htmlFor="agent-detail-version">
                Show the schemas of
              </label>
              <select id="agent-detail-version" className="field-input" value={detailVersion.agentVersionId} onChange={(e) => setDetailVersionId(e.target.value)}>
                {versions.map((v) => (
                  <option key={v.agentVersionId} value={v.agentVersionId}>{`v${v.versionNumber} (${v.status})`}</option>
                ))}
              </select>
            </div>
            {detailVersion.status === 'Published' && <ReadOnlyNote>Version {detailVersion.versionNumber} is Published, so its schemas can no longer be changed.</ReadOnlyNote>}
            <SchemaEditor key={`in-${detailVersion.agentVersionId}`} idPrefix="detail-input-schema" label="Input schema of this version" value={detailVersion.inputSchemaJson ?? ''} disabled onChange={() => undefined} />
            <SchemaEditor key={`out-${detailVersion.agentVersionId}`} idPrefix="detail-output-schema" label="Output schema of this version" value={detailVersion.outputSchemaJson ?? ''} disabled onChange={() => undefined} />
          </section>
        )}
      </CollapsibleSection>

      <CollapsibleSection title="Where this agent is used" label="Where used">
        <AgentUsagePanel agentId={agent.agentId} onCount={onUsageCount} />
      </CollapsibleSection>
    </DetailPageLayout>
  );
}
