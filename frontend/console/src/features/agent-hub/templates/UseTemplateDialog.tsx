/**
 * File: UseTemplateDialog.tsx
 * Added 2026-11-19 (build-starter-agents). The "Use template" dialog. It asks for a model alias (required: templates ship
 * with none), an optional name, an optional project (the project selected in the URL is preselected; "All projects" is an
 * explicit choice) and the limits (prefilled from the template, same bounds as the agent editor). On success it swaps to a
 * result view: the Draft that was created, what happened to each tool (Created, Reused or NotCreated), the remaining steps as a
 * checklist, and links to the new agent draft and any new tool. Using a template never publishes; publishing stays maker-checker.
 * The alias list is read from the Models routes, which only a tenant administrator may read; for anyone else the alias is typed.
 * Updated 2026-11-25 (build-starter-agents phase 2): a template that builds tools from connections (Data Fetcher, Web Navigator) also
 * shows the connection picker (and an optional Credential asset), enforces its min and max before sending, and sends the ids and the
 * asset NAME. The result view names the connection beside each tool when it is known.
 * Updated 2026-11-25 (build-starter-agents phase 2, revision 2): when a tool is not published yet the first next step is "Publish these
 * tools first: ..." and each such tool is a direct link under it (publishing the agent is refused until they are published and added).
 */
import { useEffect, useId, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { useClients } from '@/shared/api/ClientProvider';
import type { AgentTemplateConnectionTools, AgentTemplateDetail, AgentTemplateSummary, UseAgentTemplateResult } from '@/shared/api/IAgentTemplateClient';
import { useProjects } from '@/shared/hooks/useProjects';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { Alert, Button } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { describeUseFailure } from './templateErrors';
import { TemplateConnectionPicker, validateConnectionChoice } from './TemplateConnectionPicker';

/** The start of the server's first next step when a tool is not published yet (the server words it; the dialog adds a link per tool under it). */
const PUBLISH_FIRST = 'Publish these tools first';

/** The form's text fields; numbers stay text until validated, as in the agent editor. */
interface UseForm {
  name: string;
  projectId: string;
  modelAlias: string;
  maxIterations: string;
  maxContextTokens: string;
  perResponse: string;
  perNode: string;
  /** Chosen connection ids (connection templates only). */
  connectionIds?: string[];
  /** Chosen Credential asset name, or empty (Web Navigator only). */
  credentialAsset?: string;
}

/**
 * Checks the form against the same ranges the agent editor enforces.
 * @param f The form.
 * @param needs The template's connection needs, or null/undefined for a model-only template (then the connection choice is not checked).
 * @returns The problems, empty when it can be sent. The server re-checks everything.
 */
export function validateUseForm(f: UseForm, needs?: AgentTemplateConnectionTools | null): string[] {
  const problems: string[] = needs ? validateConnectionChoice(needs, f.connectionIds ?? []) : [];
  const int = (s: string) => (/^\d+$/.test(s.trim()) ? Number(s) : Number.NaN);
  if (f.modelAlias.trim() === '') problems.push('Choose a model alias.');
  if (!(int(f.maxIterations) >= 1)) problems.push('Max iterations must be a whole number of at least 1.');
  if (!(int(f.maxContextTokens) >= 1)) problems.push('Max context tokens must be a whole number of at least 1.');
  const r = int(f.perResponse);
  const n = int(f.perNode);
  if (!(r >= 1 && r <= 64)) problems.push('Tool calls per response must be a whole number from 1 to 64.');
  if (!(n >= 1 && n <= 1000)) problems.push('Tool calls per run step must be a whole number from 1 to 1000.');
  else if (r > n) problems.push('Tool calls per run step must be at least the per-response value.');
  return problems;
}

/**
 * The result view after a successful copy.
 * @param props The result, the close callback, and the names of the connections that were chosen (by id).
 * @returns The created draft, tool outcomes, next-steps checklist and links.
 */
function UseResult({ result, onClose, connectionNames }: { result: UseAgentTemplateResult; onClose(): void; connectionNames: ReadonlyMap<string, string> }) {
  const created = result.tools.filter((t) => t.outcome === 'Created' && t.toolId);
  // Tools that exist but are not pinned (still Draft): the server's first next step names them, and each gets a direct link here.
  const unpublished = result.tools.filter((t) => t.toolId && !t.pinned && t.outcome !== 'NotCreated');
  return (
    <div className="flex flex-col gap-3">
      <Alert tone="success" title="Draft agent created">
        The agent was copied into your tenant as a Draft. Nothing has been published.
      </Alert>
      <section aria-label="Tools">
        <h3 className="text-sm font-semibold text-ink">Tools</h3>
        {result.tools.length === 0 ? (
          <p className="text-sm text-ink-muted">This template has no tools.</p>
        ) : (
          <ul className="flex flex-col gap-1 text-sm">
            {result.tools.map((t) => (
              <li key={t.toolName} className="flex flex-wrap items-center gap-2">
                <span className="font-medium text-ink">{t.toolName}</span>
                {t.connectionId && connectionNames.get(t.connectionId) && <span className="text-xs text-ink-muted">{`on ${connectionNames.get(t.connectionId)}`}</span>}
                <span className="rounded-sm bg-surface-2 px-2 py-0.5 text-xs text-ink-soft">{t.outcome}</span>
                <span className="text-xs text-ink-muted">{t.pinned ? 'Added to the agent' : 'Not added to the agent yet'}</span>
              </li>
            ))}
          </ul>
        )}
      </section>
      <section aria-label="Next steps">
        <h3 className="text-sm font-semibold text-ink">Next steps</h3>
        <ul className="flex flex-col gap-1 text-sm text-ink-soft">
          {result.nextSteps.map((s, index) => (
            <li key={s}>
              <label className="flex items-start gap-2">
                <input type="checkbox" className="mt-1" />
                <span>{s}</span>
              </label>
              {index === 0 && unpublished.length > 0 && s.startsWith(PUBLISH_FIRST) && (
                <p className="ml-6 mt-1 flex flex-wrap gap-2 text-sm" aria-label="Tools to publish">
                  {unpublished.map((t) => (
                    <Link key={t.toolId} className="text-brand underline" to={`/agent-hub?tab=tools&tool=${encodeURIComponent(t.toolId as string)}`} onClick={onClose}>
                      {t.toolName}
                    </Link>
                  ))}
                </p>
              )}
            </li>
          ))}
        </ul>
      </section>
      <div className="flex flex-wrap justify-end gap-2">
        {created.map((t) => (
          <Link key={t.toolName} className="btn-secondary" to={`/agent-hub?tab=tools&tool=${encodeURIComponent(t.toolId as string)}`} onClick={onClose}>
            {`Open tool ${t.toolName}`}
          </Link>
        ))}
        <Link className="btn-primary" to={`/agent-hub?tab=agents&agent=${encodeURIComponent(result.agentId)}`} onClick={onClose}>
          Open agent draft
        </Link>
      </div>
    </div>
  );
}

/**
 * The Use template dialog.
 * @param props The template and the close callback.
 * @returns A modal that shows the form, then the result.
 * @remarks
 * Steps:
 * 1. Read the template detail (for the limits and the suggested alias) and, in parallel, the alias list; a failed alias read falls back to typing.
 * 2. Prefill the form once; the project starts as the project in the URL, or All projects.
 * 3. On submit validate locally (including the connection min and max), then POST with the connection ids and the Credential asset name; a refusal is shown in the dialog (409, 400, 404, 403) and nothing is created.
 * 4. On success show the result view.
 */
export function UseTemplateDialog({ template, onClose }: { template: AgentTemplateSummary; onClose(): void }) {
  const id = useId();
  const { agentTemplateClient, llmSettingsClient, connectionsClient } = useClients();
  const [connectionNames, setConnectionNames] = useState<ReadonlyMap<string, string>>(new Map());
  const needs = template.connectionTools ?? null;
  const { projects } = useProjects();
  const { projectId: scopedProject } = useProjectScope();
  const [detail, setDetail] = useState<AgentTemplateDetail | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [aliases, setAliases] = useState<string[] | null>(null);
  const [form, setForm] = useState<UseForm | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [problems, setProblems] = useState<string[]>([]);
  const [result, setResult] = useState<UseAgentTemplateResult | null>(null);

  useEffect(() => {
    let cancelled = false;
    Promise.all([agentTemplateClient.getTemplate(template.templateId), llmSettingsClient.listRoutes().then((r) => r.routes.filter((x) => x.routeKind === 'Alias').map((x) => x.routeKey)).catch(() => null)])
      .then(([d, list]) => {
        if (cancelled) return;
        setDetail(d);
        setAliases(list);
        const suggested = d.suggestedModelAlias ?? '';
        setForm({
          name: '',
          projectId: scopedProject ?? '',
          modelAlias: list === null || list.includes(suggested) ? suggested : '',
          maxIterations: String(d.limits.maxIterations),
          maxContextTokens: String(d.limits.maxContextTokens),
          perResponse: String(d.limits.maxToolCallsPerResponse),
          perNode: String(d.limits.maxToolCallsPerNode),
          connectionIds: [],
          credentialAsset: '',
        });
      })
      .catch((e: unknown) => {
        if (!cancelled) setLoadError(describeUseFailure(e).replace(' Nothing was created.', ''));
      });
    return () => {
      cancelled = true;
    };
    // The form is prefilled once per opened template.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [template.templateId]);

  /** Sets one form field. */
  function set<K extends keyof UseForm>(key: K, value: UseForm[K]) {
    setForm((f) => (f ? { ...f, [key]: value } : f));
  }

  /** Validates, then sends the choices; shows the refusal in the dialog when the server says no. */
  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!form) return;
    const found = validateUseForm(form, needs);
    setProblems(found);
    if (found.length > 0) return;
    setBusy(true);
    setError(null);
    try {
      const created = await agentTemplateClient.useTemplate(template.templateId, {
        ...(form.name.trim() ? { name: form.name.trim() } : {}),
        projectId: form.projectId || null,
        modelAlias: form.modelAlias.trim(),
        maxIterations: Number(form.maxIterations),
        maxContextTokens: Number(form.maxContextTokens),
        maxToolCallsPerResponse: Number(form.perResponse),
        maxToolCallsPerNode: Number(form.perNode),
        ...(needs ? { connectionIds: form.connectionIds ?? [] } : {}),
        ...(needs?.secureTextOptional && form.credentialAsset ? { credentialAsset: form.credentialAsset } : {}),
      });
      // Names are a convenience for the result view; a failed read just leaves them out.
      if (needs) {
        const all = await connectionsClient.listConnections().catch(() => []);
        setConnectionNames(new Map(all.map((c) => [c.connectionId, c.name])));
      }
      setResult(created);
    } catch (err) {
      setError(describeUseFailure(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Dialog title={result ? 'Template used' : `Use ${template.name}`} onClose={onClose} widthClass="max-w-2xl">
      {result ? (
        <UseResult result={result} onClose={onClose} connectionNames={connectionNames} />
      ) : loadError ? (
        <Alert tone="danger">{loadError}</Alert>
      ) : !form || !detail ? (
        <p role="status" className="text-sm text-ink-soft">
          Loading the template…
        </p>
      ) : (
        <form className="flex flex-col gap-3" onSubmit={(e) => void submit(e)} noValidate>
          <p className="text-sm text-ink-soft">This copies the template into your tenant as a Draft agent. Nothing is published.</p>
          <div>
            <label className="field-label" htmlFor={`${id}-alias`}>
              Model alias
            </label>
            {aliases && aliases.length > 0 ? (
              <select id={`${id}-alias`} className="field-input" value={form.modelAlias} onChange={(e) => set('modelAlias', e.target.value)}>
                <option value="">Choose an alias…</option>
                {aliases.map((a) => (
                  <option key={a} value={a}>
                    {a}
                  </option>
                ))}
              </select>
            ) : (
              <>
                <input id={`${id}-alias`} className="field-input" value={form.modelAlias} onChange={(e) => set('modelAlias', e.target.value)} />
                <p className="mt-1 text-xs text-ink-muted">Type a configured alias such as standard. Only an Admin can list the aliases (Configure, Models).</p>
              </>
            )}
          </div>
          <div>
            <label className="field-label" htmlFor={`${id}-name`}>
              Name (optional)
            </label>
            <input id={`${id}-name`} className="field-input" value={form.name} placeholder={template.name} onChange={(e) => set('name', e.target.value)} />
          </div>
          <div>
            <label className="field-label" htmlFor={`${id}-project`}>
              Project
            </label>
            <select id={`${id}-project`} className="field-input" value={form.projectId} onChange={(e) => set('projectId', e.target.value)}>
              <option value="">All projects (tenant-wide)</option>
              {projects
                .filter((p) => p.statusCode === 'Active')
                .map((p) => (
                  <option key={p.projectId} value={p.projectId}>
                    {p.name}
                  </option>
                ))}
            </select>
          </div>
          {needs && (
            <TemplateConnectionPicker
              needs={needs}
              connectionIds={form.connectionIds ?? []}
              credentialAsset={form.credentialAsset ?? ''}
              projectId={form.projectId || null}
              onConnections={(ids) => set('connectionIds', ids)}
              onAsset={(name) => set('credentialAsset', name)}
            />
          )}
          <fieldset className="grid grid-cols-2 gap-3">
            <legend className="field-label">Limits</legend>
            <div>
              <label className="field-label" htmlFor={`${id}-iter`}>
                Max iterations
              </label>
              <input id={`${id}-iter`} className="field-input" inputMode="numeric" value={form.maxIterations} onChange={(e) => set('maxIterations', e.target.value)} />
            </div>
            <div>
              <label className="field-label" htmlFor={`${id}-ctx`}>
                Max context tokens
              </label>
              <input id={`${id}-ctx`} className="field-input" inputMode="numeric" value={form.maxContextTokens} onChange={(e) => set('maxContextTokens', e.target.value)} />
            </div>
            <div>
              <label className="field-label" htmlFor={`${id}-resp`}>
                Tool calls per response
              </label>
              <input id={`${id}-resp`} className="field-input" inputMode="numeric" value={form.perResponse} onChange={(e) => set('perResponse', e.target.value)} />
            </div>
            <div>
              <label className="field-label" htmlFor={`${id}-node`}>
                Tool calls per run step
              </label>
              <input id={`${id}-node`} className="field-input" inputMode="numeric" value={form.perNode} onChange={(e) => set('perNode', e.target.value)} />
            </div>
          </fieldset>
          {problems.length > 0 && (
            <Alert tone="danger" title="Check these before continuing">
              <ul className="list-disc pl-4">
                {problems.map((p) => (
                  <li key={p}>{p}</li>
                ))}
              </ul>
            </Alert>
          )}
          {error && <Alert tone="danger">{error}</Alert>}
          <div className="flex justify-end gap-2">
            <Button onClick={onClose} disabled={busy}>
              Cancel
            </Button>
            <Button type="submit" variant="primary" disabled={busy}>
              {busy ? 'Creating…' : 'Create draft agent'}
            </Button>
          </div>
        </form>
      )}
    </Dialog>
  );
}
