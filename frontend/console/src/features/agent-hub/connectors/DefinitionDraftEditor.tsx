/**
 * File: DefinitionDraftEditor.tsx
 * Added 2026-11-18 (build-connector-framework). The draft editor of one connector definition: the SAME manifest text
 * shown two ways, a form (display name, description, icon, version, authentication type, timeout, and each operation's
 * key, name, category, description, method, path and records path) and a JSON view of the whole manifest. Edits in
 * either view change the one text, so they cannot disagree. Saving sends the parsed manifest as the draft; the server's
 * validator is the authority and its per-path problems are listed on failure. There is no side effect control: only
 * read operations (GET, HEAD) exist. When the newest version is already published the editor starts a copy as the
 * next draft. Nothing here can hold a secret: the auth block names a TYPE only; the credential is a scope on a connection.
 */
import { useId, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { DefinitionVersionSummary } from '@/shared/api/IConnectorFrameworkClient';
import { Button } from '@/shared/ui';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { ICON_KEYS, describeFrameworkFailure, isIconKey, type FrameworkFailure } from './connectorDisplay';
import { addOperation, parseManifestObject, readDisplay, readOperations, removeOperation, stringifyManifest, updateDisplay, updateOperation, type Manifest } from './manifestForm';

/** The authentication types a manifest may name. */
const AUTH_TYPES = ['none', 'apiKey', 'bearer', 'basic', 'oauth2ClientCredentials', 'databaseLogin'] as const;

/**
 * The loader around the editor: reads the version's manifest, then renders the editor.
 * @param props The definition, the version to edit (the draft, else the newest), whether it is a draft, and the callbacks.
 * @returns A load notice, or the editor.
 */
export function DefinitionDraftEditor({
  definitionId,
  version,
  isDraft,
  readOnly,
  onSaved,
  onFailure,
}: {
  definitionId: string;
  version: DefinitionVersionSummary;
  isDraft: boolean;
  readOnly: boolean;
  onSaved(): void;
  onFailure(f: FrameworkFailure): void;
}) {
  const { connectorDefinitionsClient } = useClients();
  const { state, reload } = useHubLoad(() => connectorDefinitionsClient.getVersion(version.definitionVersionId), [connectorDefinitionsClient, version.definitionVersionId, version.rowVersion]);
  return (
    <section aria-label="Draft editor" className="flex flex-col gap-3">
      <h3 className="font-display text-lg font-semibold text-ink">{isDraft ? `Draft version ${version.versionNumber}` : `Next draft (copy of version ${version.versionNumber})`}</h3>
      {!isDraft && !readOnly && <p className="text-sm text-ink-soft">{`Version ${version.versionNumber} is ${version.status}. Saving starts a new draft from these values.`}</p>}
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="the manifest" onRetry={reload} />
      {state.status === 'ready' && <EditorBody definitionId={definitionId} initialText={stringifyManifest(parseManifestObject(state.data.manifestJson) ?? {})} rawText={state.data.manifestJson} readOnly={readOnly} onSaved={onSaved} onFailure={onFailure} />}
    </section>
  );
}

/**
 * The editor itself.
 * @param props The starting text and the callbacks.
 * @returns The Form / JSON switch, the active view and the Save button.
 * @remarks
 * Steps:
 * 1. Hold the manifest text. The form view parses it on every render; if it is not a JSON object the form says so and points to the JSON view.
 * 2. A form change rewrites the text; a JSON change replaces it.
 * 3. Save is enabled when the text changed and is a JSON object. It sends the parsed manifest; a failure lists each invalid path as plain text.
 */
function EditorBody({
  definitionId,
  initialText,
  rawText,
  readOnly,
  onSaved,
  onFailure,
}: {
  definitionId: string;
  initialText: string;
  rawText: string;
  readOnly: boolean;
  onSaved(): void;
  onFailure(f: FrameworkFailure): void;
}) {
  const { connectorDefinitionsClient } = useClients();
  const base = useId();
  const start = parseManifestObject(rawText) ? initialText : rawText;
  const [text, setText] = useState(start);
  const [view, setView] = useState<'form' | 'json'>('form');
  const [busy, setBusy] = useState(false);
  const manifest = parseManifestObject(text);
  const dirty = text !== start;

  /** Applies a form change to the text. */
  const change = (fn: (m: Manifest) => Manifest) => {
    if (manifest) setText(stringifyManifest(fn(manifest)));
  };

  /** Saves the draft. */
  async function save() {
    if (!manifest) return;
    setBusy(true);
    try {
      await connectorDefinitionsClient.saveDraft(definitionId, manifest);
      onSaved();
    } catch (e) {
      onFailure(describeFrameworkFailure(e, 'save this draft'));
    } finally {
      setBusy(false);
    }
  }

  const display = manifest ? readDisplay(manifest) : null;
  const ops = manifest ? readOperations(manifest) : [];
  const auth = manifest && typeof manifest.auth === 'object' && manifest.auth !== null ? (manifest.auth as Manifest) : {};
  const authType = typeof auth.type === 'string' ? auth.type : 'none';
  const timeout = typeof manifest?.timeoutSeconds === 'number' ? String(manifest.timeoutSeconds) : '';

  return (
    <div className="flex flex-col gap-3">
      <div role="group" aria-label="Editor view" className="flex gap-1">
        <Button size="sm" variant={view === 'form' ? 'primary' : 'secondary'} aria-pressed={view === 'form'} onClick={() => setView('form')}>
          Form
        </Button>
        <Button size="sm" variant={view === 'json' ? 'primary' : 'secondary'} aria-pressed={view === 'json'} onClick={() => setView('json')}>
          JSON
        </Button>
      </div>

      {view === 'json' ? (
        <div>
          <label className="field-label" htmlFor={`${base}-json`}>
            Manifest (JSON)
          </label>
          <textarea id={`${base}-json`} className="field-input font-mono" rows={18} value={text} readOnly={readOnly} onChange={(e) => setText(e.target.value)} />
          {!manifest && <p className="mt-1 text-xs text-danger">This is not valid JSON for an object.</p>}
          <p className="mt-1 text-xs text-ink-muted">Never put a secret here: the server refuses content that looks like one. Credentials are named on a connection, not in a definition.</p>
        </div>
      ) : !manifest || !display ? (
        <p className="text-sm text-danger">The manifest is not a JSON object, so the form cannot show it. Fix it in the JSON view.</p>
      ) : (
        <fieldset className="flex flex-col gap-4" disabled={readOnly}>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <div>
              <label className="field-label" htmlFor={`${base}-name`}>
                Display name
              </label>
              <input id={`${base}-name`} className="field-input" maxLength={200} value={display.name} onChange={(e) => change((m) => updateDisplay(m, { name: e.target.value }))} />
            </div>
            <div>
              <label className="field-label" htmlFor={`${base}-icon`}>
                Icon
              </label>
              <select id={`${base}-icon`} className="field-input" value={isIconKey(display.iconKey) ? display.iconKey : 'generic'} onChange={(e) => change((m) => updateDisplay(m, { iconKey: e.target.value }))}>
                {ICON_KEYS.map((k) => (
                  <option key={k} value={k}>
                    {k}
                  </option>
                ))}
              </select>
            </div>
            <div className="sm:col-span-2">
              <label className="field-label" htmlFor={`${base}-desc`}>
                Description
              </label>
              <textarea id={`${base}-desc`} className="field-input" rows={2} maxLength={2000} value={display.description} onChange={(e) => change((m) => updateDisplay(m, { description: e.target.value }))} />
              <p className="mt-1 text-xs text-ink-muted">Plain text. Markdown and HTML are shown as typed.</p>
            </div>
            <div>
              <label className="field-label" htmlFor={`${base}-version`}>
                Manifest version label
              </label>
              <input id={`${base}-version`} className="field-input" value={typeof manifest.version === 'string' ? manifest.version : ''} onChange={(e) => change((m) => ({ ...m, version: e.target.value }))} />
            </div>
            <div>
              <label className="field-label" htmlFor={`${base}-auth`}>
                Authentication type
              </label>
              <select id={`${base}-auth`} className="field-input" value={authType} onChange={(e) =>
                  change((m) => {
                    const { placement: _p, ...rest } = auth;
                    void _p;
                    return { ...m, auth: e.target.value === 'databaseLogin' ? { ...rest, type: e.target.value, placement: { in: 'database-login' } } : { ...auth, type: e.target.value } };
                  })
                }
              >
                {AUTH_TYPES.map((t) => (
                  <option key={t} value={t}>
                    {t}
                  </option>
                ))}
              </select>
              <p className="mt-1 text-xs text-ink-muted">A type only. The credential is a scope you name on the connection.</p>
              {authType === 'databaseLogin' && <p className="mt-1 text-xs text-ink-muted" data-testid="auth-database-login-note">The HTTP engine refuses this; it is for the relational engine. Its placement is database-login.</p>}
            </div>
            <div>
              <label className="field-label" htmlFor={`${base}-timeout`}>
                Timeout (seconds, 1 to 30)
              </label>
              <input
                id={`${base}-timeout`}
                className="field-input"
                inputMode="numeric"
                value={timeout}
                onChange={(e) =>
                  change((m) => {
                    const { timeoutSeconds: _drop, ...rest } = m;
                    void _drop;
                    return e.target.value.trim() === '' || Number.isNaN(Number(e.target.value)) ? rest : { ...rest, timeoutSeconds: Number(e.target.value) };
                  })
                }
              />
            </div>
          </div>

          <div className="flex flex-col gap-3">
            <h4 className="text-sm font-medium text-ink">{`Operations (${ops.length})`}</h4>
            <p className="text-xs text-ink-muted">Operations only read data (GET or HEAD). Parameters, paging and schemas are edited in the JSON view.</p>
            {ops.map((o, i) => (
              <div key={i} className="flex flex-col gap-2 rounded-md border border-line bg-surface p-3" data-testid={`op-form-${i}`}>
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
                  <div>
                    <label className="field-label" htmlFor={`${base}-op${i}-key`}>
                      {`Operation ${i + 1} key`}
                    </label>
                    <input id={`${base}-op${i}-key`} className="field-input font-mono" value={o.key} onChange={(e) => change((m) => updateOperation(m, i, { key: e.target.value }))} />
                  </div>
                  <div>
                    <label className="field-label" htmlFor={`${base}-op${i}-name`}>
                      {`Operation ${i + 1} name`}
                    </label>
                    <input id={`${base}-op${i}-name`} className="field-input" value={o.displayName} onChange={(e) => change((m) => updateOperation(m, i, { displayName: e.target.value }))} />
                  </div>
                  <div>
                    <label className="field-label" htmlFor={`${base}-op${i}-cat`}>
                      {`Operation ${i + 1} category`}
                    </label>
                    <input id={`${base}-op${i}-cat`} className="field-input" value={o.category} onChange={(e) => change((m) => updateOperation(m, i, { category: e.target.value }))} />
                  </div>
                </div>
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-[8rem,1fr,1fr]">
                  <div>
                    <label className="field-label" htmlFor={`${base}-op${i}-method`}>
                      {`Operation ${i + 1} method`}
                    </label>
                    <select id={`${base}-op${i}-method`} className="field-input" value={o.method} onChange={(e) => change((m) => updateOperation(m, i, { method: e.target.value }))}>
                      <option value="GET">GET</option>
                      <option value="HEAD">HEAD</option>
                    </select>
                  </div>
                  <div>
                    <label className="field-label" htmlFor={`${base}-op${i}-path`}>
                      {`Operation ${i + 1} path`}
                    </label>
                    <input id={`${base}-op${i}-path`} className="field-input font-mono" value={o.path} onChange={(e) => change((m) => updateOperation(m, i, { path: e.target.value }))} />
                  </div>
                  <div>
                    <label className="field-label" htmlFor={`${base}-op${i}-records`}>
                      {`Operation ${i + 1} records path`}
                    </label>
                    <input id={`${base}-op${i}-records`} className="field-input font-mono" value={o.recordsPath} onChange={(e) => change((m) => updateOperation(m, i, { recordsPath: e.target.value }))} />
                  </div>
                </div>
                <div>
                  <label className="field-label" htmlFor={`${base}-op${i}-desc`}>
                    {`Operation ${i + 1} description`}
                  </label>
                  <textarea id={`${base}-op${i}-desc`} className="field-input" rows={2} value={o.description} onChange={(e) => change((m) => updateOperation(m, i, { description: e.target.value }))} />
                </div>
                {!readOnly && (
                  <div>
                    <Button size="sm" variant="danger-text" onClick={() => change((m) => removeOperation(m, i))} aria-label={`Remove operation ${i + 1}`}>
                      Remove operation
                    </Button>
                  </div>
                )}
              </div>
            ))}
            {!readOnly && (
              <div>
                <Button size="sm" onClick={() => change(addOperation)}>
                  Add operation
                </Button>
              </div>
            )}
          </div>
        </fieldset>
      )}

      {!readOnly && (
        <div className="flex flex-wrap items-center gap-2">
          <Button variant="primary" disabled={busy || !dirty || !manifest} onClick={() => void save()}>
            Save draft
          </Button>
          {dirty && <span className="text-xs text-ink-muted">Save your changes first: you publish exactly what was saved.</span>}
        </div>
      )}
    </div>
  );
}
