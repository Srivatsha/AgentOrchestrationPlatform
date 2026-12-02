/**
 * File: WizardLinkSection.tsx
 * Added 2026-12-02 (build-simple-approvals). The optional "Link to a project" part of the wizard's Review step. A maker may choose one project, the
 * login that project signs in with and the data it may read, exactly as the Link a project dialog does; the choices travel with Submit for approval,
 * and one approval then activates the connection and approves that link. It reuses the link client's choices (logins the server's kind rule offers,
 * items) and the link wording helpers; it never takes a username or password (a new login is added from the connection's Projects tab afterwards).
 * It reports a ready `SubmitLinkInput` (or null) and whether the picks are still incomplete, so Review can hold Submit back until they are.
 */
import { useEffect, useId, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { SubmitLinkInput } from '@/shared/api/IConnectionWizardClient';
import type { LinkChoices } from '@/shared/api/IProjectLinksClient';
import { Alert } from '@/shared/ui';
import { kindLine } from '../links/linkWords';

/** One project the maker may pick. */
interface PickableProject {
  id: string;
  name: string;
}

/** The plain sentence for each refusal code of a submit that carried a link; the server's own sentence is used for any other code. */
const LINK_REFUSAL: Record<string, string> = {
  PROJECT_ADMIN_REQUIRED: 'Only an admin of that project can link a connection to it. Pick another project, or untick the link and ask a project admin to link it later.',
  LINK_TARGET_NOT_FOUND: 'That project was not found. Pick another one.',
  LOGIN_REQUIRED: 'This connection needs a login for the project. Choose one.',
  LOGIN_KIND_NOT_ACCEPTED: 'That login is not the kind this connection accepts. Choose another login.',
  DATA_SCOPE_INVALID: 'Choose everything, or tick at least one item.',
  OPERATION_UNKNOWN: 'One of the ticked items is not part of this connection. Untick it and try again.',
  LINK_RATE_LIMITED: 'Too many link requests just now. Wait a few minutes and try again.',
  LINK_UNAVAILABLE: 'A link for this project is already waiting or cannot be requested right now. Open the connection to see it.',
};

/**
 * Words a refused submit that carried a link.
 * @param e The caught error.
 * @returns The sentence for a known link code; otherwise null, so the caller words it as any other submit failure.
 */
export function linkRefusalWords(e: unknown): string | null {
  if (!(e instanceof ApiError) || !e.code) return null;
  return LINK_REFUSAL[e.code] ?? null;
}

/**
 * The optional link part of Review.
 * @param props The saved connection's id and the callback that receives the ready link (or null) and whether the picks are incomplete.
 * @returns A tick box that opens the project, login and data picks.
 * @remarks
 * Steps:
 * 1. Untick: report no link and complete.
 * 2. Tick: read the projects the maker can see (active ones). Choosing one loads that project's choices for this connection.
 * 3. A login is required when the connection uses one: the select lists the logins the server offers, with its kind line. Data is everything, or only the ticked items.
 * 4. Report the ready input once the project (and the login, when needed) is chosen and a selected scope has at least one tick; until then report incomplete.
 */
export function WizardLinkSection({ connectionId, onChange }: { connectionId: string; onChange(link: SubmitLinkInput | null, incomplete: boolean): void }) {
  const { projectClient, projectLinksClient } = useClients();
  const idBase = useId();
  const [on, setOn] = useState(false);
  const [projects, setProjects] = useState<PickableProject[] | null>(null);
  const [projectsError, setProjectsError] = useState(false);
  const [projectId, setProjectId] = useState('');
  const [choices, setChoices] = useState<LinkChoices | null>(null);
  const [choicesError, setChoicesError] = useState(false);
  const [loginId, setLoginId] = useState('');
  const [dataScope, setDataScope] = useState<'all' | 'selected'>('all');
  const [ticked, setTicked] = useState<ReadonlySet<string>>(new Set());

  // Read the projects the first time the box is ticked.
  useEffect(() => {
    if (!on || projects !== null || projectsError) return;
    let cancelled = false;
    projectClient
      .listProjects()
      .then((all) => {
        if (!cancelled) setProjects(all.filter((p) => p.statusCode === 'Active').map((p) => ({ id: p.projectId, name: p.name })));
      })
      .catch(() => {
        if (!cancelled) setProjectsError(true);
      });
    return () => {
      cancelled = true;
    };
  }, [on, projects, projectsError, projectClient]);

  // Load the choices for the picked project.
  useEffect(() => {
    setChoices(null);
    setChoicesError(false);
    setLoginId('');
    setDataScope('all');
    setTicked(new Set());
    if (!on || projectId === '') return;
    let cancelled = false;
    projectLinksClient
      .getChoices(connectionId, projectId)
      .then((c) => {
        if (!cancelled) setChoices(c);
      })
      .catch(() => {
        if (!cancelled) setChoicesError(true);
      });
    return () => {
      cancelled = true;
    };
  }, [on, projectId, connectionId, projectLinksClient]);

  // Tell Review what is ready.
  useEffect(() => {
    if (!on) {
      onChange(null, false);
      return;
    }
    const needsLogin = choices?.needsLogin ?? true;
    const ready = projectId !== '' && choices !== null && (!needsLogin || loginId !== '') && (dataScope === 'all' || ticked.size > 0);
    onChange(ready ? { projectId, credentialAssetId: needsLogin ? loginId : null, dataScope, operations: dataScope === 'selected' ? [...ticked] : [] } : null, !ready);
    // onChange is the parent's setter; the picks are the only inputs.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [on, projectId, choices, loginId, dataScope, ticked]);

  // Leaving Review drops the picks, so a stale link is never sent.
  useEffect(
    () => () => onChange(null, false),
    // Runs only on unmount.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [],
  );

  const logins = choices?.logins ?? [];
  const hasOps = (choices?.operations.length ?? 0) > 0;

  return (
    <fieldset className="flex flex-col gap-3 rounded-lg border border-line p-4" data-testid="wizard-link-section">
      <legend className="px-1 text-sm font-semibold text-ink">Link to a project (optional)</legend>
      <label className="flex items-center gap-2 text-sm text-ink">
        <input type="checkbox" checked={on} onChange={(e) => setOn(e.target.checked)} aria-describedby={`${idBase}-hint`} />
        Link this connection to a project when I submit it
      </label>
      <p id={`${idBase}-hint`} className="text-xs text-ink-muted">
        One approval then covers the connection and this link. You must be an admin of the project. You can link more projects later from the connection&apos;s Projects tab.
      </p>
      {on && projectsError && <Alert tone="warning">The projects could not be read. Untick the link, or try again later.</Alert>}
      {on && projects === null && !projectsError && <p className="text-sm text-ink-soft">Loading the projects…</p>}
      {on && projects !== null && (
        <div className="flex flex-col gap-3">
          <div>
            <label className="field-label" htmlFor={`${idBase}-project`}>
              Project
            </label>
            <select id={`${idBase}-project`} className="field-input" value={projectId} onChange={(e) => setProjectId(e.target.value)}>
              <option value="">Choose a project</option>
              {projects.map((p) => (
                <option key={p.id} value={p.id}>
                  {p.name}
                </option>
              ))}
            </select>
            {projects.length === 0 && <p className="mt-1 text-xs text-ink-muted">There is no active project to link to.</p>}
          </div>
          {projectId !== '' && choicesError && <Alert tone="warning">The choices for this project could not be read. Pick the project again, or untick the link.</Alert>}
          {projectId !== '' && !choices && !choicesError && <p className="text-sm text-ink-soft">Loading the choices…</p>}
          {choices && (
            <>
              {choices.needsLogin ? (
                <div>
                  <label className="field-label" htmlFor={`${idBase}-login`}>
                    How this project signs in
                  </label>
                  <select id={`${idBase}-login`} className="field-input" value={loginId} onChange={(e) => setLoginId(e.target.value)}>
                    <option value="">Choose a login</option>
                    {logins.map((l) => (
                      <option key={l.assetId} value={l.assetId}>
                        {`${l.name} (${l.scope === 'project' ? 'project asset' : 'shared asset'} · ${l.kindLabel})`}
                      </option>
                    ))}
                  </select>
                  <p className="mt-1 text-xs text-ink-muted" data-testid="wizard-link-kind-line">
                    {kindLine(choices.offeredKindLabel, choices.connectionTypeKey)}
                  </p>
                  {logins.length === 0 && <p className="mt-1 text-xs text-ink-muted">No login fits this connection yet. Link the project later from the Projects tab, where a new login can be added.</p>}
                </div>
              ) : (
                <p className="text-sm text-ink-soft" data-testid="wizard-link-no-login">
                  This connection does not use a login, so there is nothing to choose here.
                </p>
              )}
              {hasOps ? (
                <fieldset className="flex flex-col gap-2">
                  <legend className="text-sm font-medium text-ink">Data it can read</legend>
                  <label className="flex items-center gap-2 text-sm text-ink">
                    <input type="radio" name={`${idBase}-scope`} checked={dataScope === 'all'} onChange={() => setDataScope('all')} />
                    {`Everything this connection offers (${choices.operations.length})`}
                  </label>
                  <label className="flex items-center gap-2 text-sm text-ink">
                    <input type="radio" name={`${idBase}-scope`} checked={dataScope === 'selected'} onChange={() => setDataScope('selected')} />
                    Only what I pick
                  </label>
                  {dataScope === 'selected' && (
                    <ul className="flex flex-col gap-1 pl-6">
                      {choices.operations.map((o) => (
                        <li key={o.key}>
                          <label className="flex items-center gap-2 text-sm text-ink">
                            <input
                              type="checkbox"
                              checked={ticked.has(o.key)}
                              onChange={(e) => {
                                const next = new Set(ticked);
                                if (e.target.checked) next.add(o.key);
                                else next.delete(o.key);
                                setTicked(next);
                              }}
                            />
                            {`${o.displayName}${o.kindLabel ? ` (${o.kindLabel})` : ''}`}
                          </label>
                        </li>
                      ))}
                    </ul>
                  )}
                  {dataScope === 'selected' && ticked.size === 0 && <p className="text-xs text-ink-muted">Tick at least one item, or choose everything.</p>}
                </fieldset>
              ) : (
                <p className="text-sm text-ink-soft" data-testid="wizard-link-all-data">
                  The project gets everything this connection offers once it is approved.
                </p>
              )}
            </>
          )}
        </div>
      )}
    </fieldset>
  );
}
