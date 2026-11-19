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
 */
import { useEffect, useMemo, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { SchemaEditor, type SchemaProblem } from '@/shared/schema/SchemaEditor';
import { schemaTextProblem } from '@/shared/schema/schemaForm';
import type { AgentDetail, AgentDraftInput, AgentToolCallSettings, AgentVersionDefinition } from '@/shared/api/IAgentCatalogClient';
import type { ToolVersionDefinition } from '@/shared/api/IToolCatalogClient';
import { Alert, Button, ReadOnlyNote } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { IconArchive } from '@/shared/ui/icons';
import { HubLoadNotice, ProjectCell, StatusPill, hubStatusOf } from './HubParts';
import { AgentUsagePanel } from './UsagePanels';
import { DiffText, FieldChangeList, VersionCompare } from './VersionCompare';
import { EXTRACTOR_INPUT, EXTRACTOR_OUTPUT, VALIDATOR_INPUT, VALIDATOR_OUTPUT } from './schemaExamples';
import { agentFieldChanges, diffLines, schemaDiff } from './versionDiff';
import { describeCatalogFailure, publishWarningText, type CatalogFailure } from './publishErrors';
import { useAgentHubAccess } from './useAgentHubAccess';
import { useHubLoad } from './useHubLoad';

/** The editable text form of an agent's working copy (numbers are text while typing). */
interface AgentForm {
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
}

/** Starting values for an agent with no version yet (inside the server's limits). */
const DEFAULT_FORM: AgentForm = { instructions: '', modelAlias: '', maxIterations: '10', maxContextTokens: '8000', perResponse: '8', perNode: '32', toolVersionIds: [], inputSchema: '', outputSchema: '' };

/**
 * Builds the form from a version.
 * @param v The version to copy, or undefined for a brand-new agent.
 * @returns The form values.
 */
function formFrom(v: AgentVersionDefinition | undefined): AgentForm {
  if (!v) return DEFAULT_FORM;
  return {
    instructions: v.systemInstructions,
    modelAlias: v.modelAlias ?? '',
    maxIterations: String(v.maxIterations),
    maxContextTokens: String(v.maxContextTokens),
    perResponse: String(v.maxToolCallsPerResponse),
    perNode: String(v.maxToolCallsPerNode),
    toolVersionIds: [...v.toolVersionIds],
    inputSchema: v.inputSchemaJson ?? '',
    outputSchema: v.outputSchemaJson ?? '',
  };
}

/**
 * Checks the form against the server's ranges so the user hears about a problem before a round trip.
 * @param f The form.
 * @returns A list of problems; empty when the form can be saved. The server re-checks everything.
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
 * @returns The draft input; an empty model alias becomes null (the default route).
 */
function toDraft(f: AgentForm): AgentDraftInput {
  return {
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

/**
 * The agent editor page body.
 * @param props The agent to edit and the back callback.
 * @returns Loading, error or forbidden notices, or the editor.
 * @remarks
 * Steps:
 * 1. Load the agent with every version (drafts included).
 * 2. Hold the success notice and the last failure here, above the form, so they survive the reload that follows a save or a 409.
 * 3. Render the form keyed by what the server holds, so a reload resets it to the truth.
 */
export function AgentEditor({ agentId, onBack }: { agentId: string; onBack(): void }) {
  const { agentAuthoringClient } = useClients();
  const { state, reload } = useHubLoad(() => agentAuthoringClient.getAgentDetail(agentId), [agentAuthoringClient, agentId]);
  const [notice, setNotice] = useState<string | null>(null);
  const [warnings, setWarnings] = useState<string[]>([]);
  const [failure, setFailure] = useState<CatalogFailure | null>(null);

  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={onBack}>
          Back to agents
        </Button>
      </div>
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="this agent" onRetry={reload} />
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
      {state.status === 'ready' && (
        <AgentFormBody
          key={`${state.data.versions.map((v) => `${v.agentVersionId}:${v.rowVersion}:${v.status}`).join('|')}:${state.data.agent.isArchived}`}
          detail={state.data}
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
          onArchived={onBack}
        />
      )}
    </div>
  );
}

/**
 * The editable part of the agent page for one loaded snapshot.
 * @param props The loaded detail and the callbacks that report outcomes to the page.
 * @returns Header, working-copy form, version history, comparison and where-used.
 * @remarks
 * Steps:
 * 1. Choose the working copy: the draft if any, else the latest version, as the form's starting values.
 * 2. Resolve each pinned tool version to a name through the tool client (and list pickable tools: Published, not archived).
 * 3. Only for a tenant administrator, read the tenant maximum for the caps hint; a failure just hides the hint.
 * 4. Save validates, then PUTs the draft. Publish is offered only when a draft exists and the form is unchanged, and asks for confirmation first.
 * 5. Archive asks for confirmation in a danger dialog, then returns to the list.
 */
function AgentFormBody({ detail, onChanged, onFailure, onArchived }: { detail: AgentDetail; onChanged(message: string, warnings?: string[]): void; onFailure(f: CatalogFailure): void; onArchived(): void }) {
  const { agentAuthoringClient, toolCatalogClient } = useClients();
  const access = useAgentHubAccess();
  const { agent } = detail;
  const versions = useMemo(() => [...detail.versions].sort((a, b) => b.versionNumber - a.versionNumber), [detail.versions]);
  const draft = versions.find((v) => v.status === 'Draft');
  const working = draft ?? versions[0];
  const initial = useMemo(() => formFrom(working), [working]);
  const [form, setForm] = useState<AgentForm>(initial);
  const [busy, setBusy] = useState(false);
  const [confirmPublish, setConfirmPublish] = useState(false);
  const [confirmArchive, setConfirmArchive] = useState(false);
  const [toolNames, setToolNames] = useState<Map<string, ToolVersionDefinition>>(new Map());
  const [pickable, setPickable] = useState<{ toolId: string; name: string; versionId: string; versionNumber: number }[]>([]);
  const [tenantMax, setTenantMax] = useState<AgentToolCallSettings | null>(null);
  const [showProblems, setShowProblems] = useState(false);
  const [schemaErrors, setSchemaErrors] = useState<{ input: SchemaProblem[]; output: SchemaProblem[] }>({ input: [], output: [] });
  const [detailVersionId, setDetailVersionId] = useState<string | null>(null);

  const detailVersion = versions.find((v) => v.agentVersionId === detailVersionId) ?? versions[0];
  const readOnly = !access.canEditAgent || agent.isArchived;
  const dirty = JSON.stringify(form) !== JSON.stringify(initial);
  const problems = validateForm(form);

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

  /** Names a tool version for lists and diffs; the id itself while it is not resolved. */
  const toolLabel = (id: string): string => {
    const tv = toolNames.get(id.toLowerCase());
    return tv ? `${tv.toolName} v${tv.versionNumber}${tv.isArchived ? ' (archived)' : ''}` : id;
  };

  /** Saves the draft; reports success or the failure to the page. */
  async function save() {
    setShowProblems(true);
    if (problems.length > 0) return;
    setBusy(true);
    setSchemaErrors({ input: [], output: [] });
    try {
      await agentAuthoringClient.saveAgentDraft(agent.agentId, toDraft(form));
      onChanged('Draft saved.');
    } catch (e) {
      if (e instanceof ApiError && e.code === 'AGENT_SCHEMA_INVALID') {
        // The server lists each schema problem with its path: show them under the schema they belong to.
        const split = splitSchemaErrors(e.errors);
        setSchemaErrors({ input: split.input, output: split.output });
        onFailure({
          kind: 'validation',
          message: `A schema was not accepted, so nothing was saved. See the problems under the schema editors.${split.other.length > 0 ? ` ${split.other.map((o) => o.message).join(' ')}` : ''}`,
          reload: false,
        });
      } else {
        onFailure(describeCatalogFailure(e, 'save this draft'));
      }
    } finally {
      setBusy(false);
    }
  }

  /** Publishes the draft with the row version this page loaded. */
  async function publish() {
    if (!draft) return;
    setConfirmPublish(false);
    setBusy(true);
    try {
      const result = await agentAuthoringClient.publishAgentVersion(draft.agentVersionId, draft.rowVersion);
      onChanged(`Version ${draft.versionNumber} is published. It can no longer be changed; edit and save to start version ${draft.versionNumber + 1}.`, (result?.warnings ?? []).map(publishWarningText));
    } catch (e) {
      onFailure(describeCatalogFailure(e, 'publish this version'));
    } finally {
      setBusy(false);
    }
  }

  /** Archives the agent, then leaves the editor. */
  async function archive() {
    setBusy(true);
    try {
      await agentAuthoringClient.archiveAgent(agent.agentId);
      setConfirmArchive(false);
      onArchived();
    } catch (e) {
      setConfirmArchive(false);
      onFailure(describeCatalogFailure(e, 'archive this agent'));
    } finally {
      setBusy(false);
    }
  }

  const set = <K extends keyof AgentForm>(key: K, value: AgentForm[K]) => setForm((f) => ({ ...f, [key]: value }));
  const pinnedToolIds = new Set(form.toolVersionIds.map((id) => toolNames.get(id.toLowerCase())?.toolId).filter(Boolean));
  const addable = pickable.filter((t) => !pinnedToolIds.has(t.toolId) && !form.toolVersionIds.some((id) => id.toLowerCase() === t.versionId.toLowerCase()));

  return (
    <div className="flex flex-col gap-6">
      <header className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h2 className="font-display text-xl font-semibold text-ink">{agent.name}</h2>
          {agent.description && <p className="text-sm text-ink-soft">{agent.description}</p>}
          <dl className="mt-2 flex flex-wrap gap-x-6 gap-y-1 text-sm">
            <div className="flex gap-1">
              <dt className="text-ink-soft">Project</dt>
              <dd>
                <ProjectCell name={agent.projectName} projectId={agent.projectId} />
              </dd>
            </div>
            <div className="flex gap-1">
              <dt className="text-ink-soft">Owner</dt>
              <dd>{agent.ownerDisplayName ?? 'Unknown'}</dd>
            </div>
            <div className="flex items-center gap-1">
              <dt className="text-ink-soft">Status</dt>
              <dd>
                <StatusPill status={hubStatusOf(agent)} />
              </dd>
            </div>
          </dl>
        </div>
        {access.canArchiveAgent && !agent.isArchived && (
          <Button variant="danger-text" disabled={busy} onClick={() => setConfirmArchive(true)}>
            <IconArchive size={14} />
            Archive agent
          </Button>
        )}
      </header>

      {agent.isArchived && <ReadOnlyNote>This agent is archived. Its published versions can still be read, but it can no longer be edited or published.</ReadOnlyNote>}
      {!agent.isArchived && !access.canEditAgent && <ReadOnlyNote>You can view this agent, but changing it needs permission to manage agents.</ReadOnlyNote>}

      <section aria-label="Working copy" className="flex flex-col gap-4">
        <h3 className="font-display text-lg font-semibold text-ink">{draft ? `Draft version ${draft.versionNumber}` : working ? `Next draft (copy of version ${working.versionNumber})` : 'First draft'}</h3>
        {!draft && working && !readOnly && <p className="text-sm text-ink-soft">Version {working.versionNumber} is {working.status}. Saving starts a new draft from these values.</p>}

        <div>
          <label className="field-label" htmlFor="agent-instructions">
            Instructions
          </label>
          <textarea id="agent-instructions" className="field-input font-mono" rows={8} value={form.instructions} disabled={readOnly} onChange={(e) => set('instructions', e.target.value)} />
        </div>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
          <div>
            <label className="field-label" htmlFor="agent-alias">
              Model alias
            </label>
            <input id="agent-alias" className="field-input" value={form.modelAlias} placeholder="Default route" disabled={readOnly} onChange={(e) => set('modelAlias', e.target.value)} />
            <p className="mt-1 text-xs text-ink-muted">A configured alias such as standard. Empty uses the default route. See Models.</p>
          </div>
          <div>
            <label className="field-label" htmlFor="agent-iterations">
              Max iterations
            </label>
            <input id="agent-iterations" className="field-input" inputMode="numeric" value={form.maxIterations} disabled={readOnly} onChange={(e) => set('maxIterations', e.target.value)} />
          </div>
          <div>
            <label className="field-label" htmlFor="agent-context">
              Max context tokens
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
                <p className="mt-1 text-xs text-ink-muted" data-testid="tenant-max-response">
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
                <p className="mt-1 text-xs text-ink-muted" data-testid="tenant-max-node">
                  {`Tenant maximum: ${tenantMax.maxToolCallsPerNode}. A higher value is refused.`}
                </p>
              )}
            </div>
          </div>
          <p className="text-xs text-ink-muted">A refused, malformed or unknown tool call still counts toward these limits.</p>
        </fieldset>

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
            <div>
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
              <p className="mt-1 text-xs text-ink-muted">Only Published versions of tools that are not archived are offered. Each tool is pinned at the version shown.</p>
            </div>
          )}
        </fieldset>

        <section aria-label="Contract" className="flex flex-col gap-4">
          <h4 className="font-display text-base font-semibold text-ink">Contract (optional)</h4>
          <p className="text-xs text-ink-muted">
            Without schemas an agent takes plain text and answers plain text. With them, workflows pass it named, typed fields and read named, typed fields back, and Studio checks the wiring. Schemas are frozen when this version is published.
          </p>
          <SchemaEditor
            idPrefix="input-schema"
            label="Input schema"
            value={form.inputSchema}
            disabled={readOnly}
            requireObjectRoot
            serverErrors={schemaErrors.input}
            onChange={(text) => {
              setSchemaErrors((s) => ({ ...s, input: [] }));
              set('inputSchema', text);
            }}
            hint="The fields a workflow step supplies to this agent, as a JSON Schema object. Leave empty for a plain-text agent."
            templates={[EXTRACTOR_INPUT, VALIDATOR_INPUT]}
          />
          <SchemaEditor
            idPrefix="output-schema"
            label="Output schema"
            value={form.outputSchema}
            disabled={readOnly}
            serverErrors={schemaErrors.output}
            onChange={(text) => {
              setSchemaErrors((s) => ({ ...s, output: [] }));
              set('outputSchema', text);
            }}
            hint={
              <>
                The shape of the agent&apos;s <span className="font-mono">result</span>. The agent hands it in through a built-in <span className="font-mono">submit_result</span> tool, and a result that does not match gets one repair attempt, then the step fails. <strong className="text-ink">The submit_result call counts toward this agent&apos;s tool-call limits</strong>, so leave room for it above.
              </>
            }
            templates={[EXTRACTOR_OUTPUT, VALIDATOR_OUTPUT]}
          />
        </section>

        {showProblems && problems.length > 0 && (
          <Alert tone="warning" title="Fix these first">
            <ul className="list-disc pl-5">
              {problems.map((p) => (
                <li key={p}>{p}</li>
              ))}
            </ul>
          </Alert>
        )}

        {(!readOnly || (access.canPublishAgent && !agent.isArchived)) && (
          <div className="flex flex-wrap items-center gap-2">
            {!readOnly && (
              <Button variant="primary" disabled={busy || !dirty} onClick={() => void save()}>
                Save draft
              </Button>
            )}
            {access.canPublishAgent && (
              <Button disabled={busy || !draft || dirty} onClick={() => setConfirmPublish(true)}>
                {draft ? `Publish version ${draft.versionNumber}` : 'Publish'}
              </Button>
            )}
            {access.canPublishAgent && draft && dirty && <span className="text-xs text-ink-muted">Save your changes first: you publish exactly what was saved.</span>}
            {access.canPublishAgent && !draft && <span className="text-xs text-ink-muted">There is no draft to publish.{!readOnly ? ' Change something and save to start one.' : ''}</span>}
          </div>
        )}
      </section>

      <section aria-label="Version history" className="flex flex-col gap-3">
        <h3 className="font-display text-lg font-semibold text-ink">Version history</h3>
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
                  <th scope="col">Model alias</th>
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
      </section>

      <section aria-label="Compare versions" className="flex flex-col gap-3">
        <h3 className="font-display text-lg font-semibold text-ink">Compare versions</h3>
        <VersionCompare versions={versions.map((v) => ({ id: v.agentVersionId, versionNumber: v.versionNumber, status: v.status }))}>
          {(fromId, toId) => {
            const from = versions.find((v) => v.agentVersionId === fromId);
            const to = versions.find((v) => v.agentVersionId === toId);
            if (!from || !to) return null;
            return (
              <div className="flex flex-col gap-3">
                <h4 className="text-sm font-medium text-ink">Instructions</h4>
                <DiffText label={`Instructions, version ${from.versionNumber} to version ${to.versionNumber}`} lines={diffLines(from.systemInstructions, to.systemInstructions)} />
                <h4 className="text-sm font-medium text-ink">Input schema</h4>
                <DiffText label={`Input schema, version ${from.versionNumber} to version ${to.versionNumber}`} lines={schemaDiff(from.inputSchemaJson, to.inputSchemaJson)} />
                <h4 className="text-sm font-medium text-ink">Output schema</h4>
                <DiffText label={`Output schema, version ${from.versionNumber} to version ${to.versionNumber}`} lines={schemaDiff(from.outputSchemaJson, to.outputSchemaJson)} />
                <h4 className="text-sm font-medium text-ink">Other fields</h4>
                <FieldChangeList changes={agentFieldChanges(from, to, toolLabel)} />
              </div>
            );
          }}
        </VersionCompare>
      </section>

      {versions.length > 0 && (
        <section aria-label="Version contract" className="flex flex-col gap-3">
          <h3 className="font-display text-lg font-semibold text-ink">Version contract</h3>
          <div>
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

      <section aria-label="Where used" className="flex flex-col gap-3">
        <h3 className="font-display text-lg font-semibold text-ink">Where used</h3>
        <AgentUsagePanel agentId={agent.agentId} />
      </section>

      {confirmPublish && draft && (
        <ConfirmDialog title="Publish version" confirmLabel={`Publish version ${draft.versionNumber}`} busy={busy} onConfirm={() => void publish()} onCancel={() => setConfirmPublish(false)}>
          Publish version {draft.versionNumber} of <strong className="text-ink">{agent.name}</strong>? A published version can never be changed. Workflows pin it by version, so publishing does not move any existing pin.
        </ConfirmDialog>
      )}
      {confirmArchive && (
        <ConfirmDialog title="Archive agent" confirmLabel="Archive" tone="danger" busy={busy} onConfirm={() => void archive()} onCancel={() => setConfirmArchive(false)}>
          Archive <strong className="text-ink">{agent.name}</strong>? It disappears from the list and from the Studio picker. Its published versions stay readable by id, and workflows that pin one keep their pin.
        </ConfirmDialog>
      )}
    </div>
  );
}
