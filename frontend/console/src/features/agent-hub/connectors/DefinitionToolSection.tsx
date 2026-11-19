/**
 * File: DefinitionToolSection.tsx
 * Added 2026-11-18 (build-connector-framework). The tool editor's definition-backed path: pick a CONNECTION (only ones with
 * an Active revision, since a tool cannot run against any other), then an OPERATION of that connection's definition, then
 * optionally a lower record cap (1 to 1,000, never above the connection's). Choosing a connection pins the definition's
 * latest published version and copies the connection's credential target and scope NAMES onto the tool (the platform
 * refuses a tool whose credential no longer matches its connection); both are shown read-only. The operations come from
 * the pinned version's manifest, so a tool never offers an operation its version does not have. Operations here only
 * read data: no side effect control appears.
 * Updated 2026-11-18 (build-connector-framework revision 1): fixed parameters. The author can fix some of the chosen
 * operation's declared parameters (pick one, enter a value typed by its declared type and enum). A fixed parameter is
 * labelled "fixed" and is not offered to the model; the server checks names, types and secrets again on save.
 * Updated 2026-11-19 (build-browser-engine): a connection whose definition has the Browser engine switches the operation
 * picker to the BrowserAutomation catalog operations (Planned ones listed but disabled), takes the fixed-parameter choices
 * from the operation's catalog input schema, and, for type_into only, offers SECURE TEXT: a checkbox, the connection's one
 * credential scope (the only scope the server accepts) and a username or password field, with the host it may be typed on.
 * There is no text box for a secret. The closed schema the model receives is previewed.
 */
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { Alert, Button } from '@/shared/ui';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { MAX_RECORDS_LIMIT } from './connectionForm';
import { pickableOperations } from '@/shared/api/pickableOperation';
import { BROWSER_CONNECTOR_TYPE, BROWSER_ENGINE, SECURE_TEXT_OPERATION, allowedHostOf, previewModelSchema, readSchemaParameters, type SecureField } from './browserTool';
import { readCredentialParameterNames, readOperationChoices, readOperationParameters, type OperationParameter } from './manifestForm';

/** The tool-form values this section owns. */
export interface PinValues {
  connectionId: string;
  /** The pinned Published definition version ("" until a connection is chosen). */
  definitionVersionId: string;
  operationKey: string;
  /** Optional tool-level cap as text ("" means the connection's cap applies). */
  maxRecords: string;
  /** Copied from the connection's Active revision (names only). */
  credentialTargetType: string;
  credentialScopeName: string;
  /** Parameters the tool fixes (empty when none). The type is the declared type at the time it was picked. */
  fixed: FixedRow[];
  /** The engine of the connection's definition ("Browser" switches this section to the browser path); empty or missing for the HTTP path. */
  engine?: string;
  /** Browser type_into only: which credential field to type as secure text, or empty for none. The scope is always the connection's own. */
  secureField?: '' | SecureField;
}

/** One fixed parameter in the form: its name, declared type and the value as text. */
export interface FixedRow {
  name: string;
  type: string;
  value: string;
}

/**
 * Turns the fixed rows into the JSON object the save route takes.
 * @param rows The rows.
 * @returns An object of typed values, or undefined when there are none (the field is then omitted).
 * @remarks Steps: integer and number rows become numbers, boolean rows become true or false, everything else stays text.
 */
export function fixedRowsToObject(rows: FixedRow[]): Record<string, string | number | boolean> | undefined {
  if (rows.length === 0) return undefined;
  const out: Record<string, string | number | boolean> = {};
  for (const r of rows) out[r.name] = r.type === 'integer' || r.type === 'number' ? Number(r.value) : r.type === 'boolean' ? r.value === 'true' : r.value;
  return out;
}

/**
 * Reads a stored fixed-parameters JSON text back into rows.
 * @param json The version's fixedParametersJson, or null.
 * @returns One row per name; the type comes from the stored JSON value.
 */
export function fixedRowsFromJson(json: string | null | undefined): FixedRow[] {
  if (!json) return [];
  try {
    const parsed: unknown = JSON.parse(json);
    if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) return [];
    return Object.entries(parsed as Record<string, unknown>).filter(([, v]) => typeof v !== 'object').map(([name, v]) => ({ name, type: typeof v === 'number' ? 'number' : typeof v === 'boolean' ? 'boolean' : 'string', value: String(v) }));
  } catch {
    return [];
  }
}

/**
 * Checks the fixed rows against the declared parameters.
 * @param rows The rows.
 * @param declared The operation's declared parameters (empty when the manifest could not be read: only the shape is then checked).
 * @param credentialNames Parameter names that carry the connector's credential (apiKey header or query name, Authorization for basic and bearer); a fixed parameter may never be one of them (case-insensitive), mirroring the server rule FIXED_PARAMETERS_INVALID.
 * @returns Plain-language problems; empty when valid.
 */
export function validateFixed(rows: FixedRow[], declared: OperationParameter[], credentialNames: readonly string[] = []): string[] {
  const problems: string[] = [];
  const carrier = new Set(credentialNames.map((n) => n.toLowerCase()));
  for (const r of rows) {
    if (carrier.has(r.name.toLowerCase())) {
      problems.push(`The fixed parameter "${r.name}" carries the connector's credential, so it cannot be fixed. The credential comes from the connection's credential scope in the vault. Remove it.`);
      continue;
    }
    const d = declared.find((p) => p.name === r.name);
    const type = d?.type ?? r.type;
    if (declared.length > 0 && !d) problems.push(`The operation does not declare a parameter named "${r.name}", so it cannot be fixed.`);
    else if (r.value.trim() === '' && type !== 'boolean') problems.push(`Enter a value for the fixed parameter "${r.name}", or remove it.`);
    else if (type === 'integer' && !/^-?\d+$/.test(r.value.trim())) problems.push(`The fixed parameter "${r.name}" must be a whole number.`);
    else if (type === 'number' && !Number.isFinite(Number(r.value))) problems.push(`The fixed parameter "${r.name}" must be a number.`);
    else if (d && d.enumValues.length > 0 && !d.enumValues.includes(r.value)) problems.push(`The fixed parameter "${r.name}" must be one of the allowed values.`);
  }
  return problems;
}

/**
 * Checks the pin values.
 * @param p The values.
 * @returns Plain-language problems; empty when the pin can be saved.
 */
export function validatePin(p: PinValues): string[] {
  const problems: string[] = [];
  if (p.connectionId === '') problems.push('Choose a connection.');
  else if (p.definitionVersionId === '') problems.push("The connection's definition has no published version, so it cannot be used by a tool yet.");
  if (p.connectionId !== '' && p.operationKey === '') problems.push('Choose an operation.');
  if (p.secureField) {
    if (p.operationKey !== SECURE_TEXT_OPERATION) problems.push('Secure text can only be used by the type_into operation.');
    if (p.credentialScopeName === '') problems.push('The connection names no credential scope, so a tool cannot type secure text. Give the connection a credential scope first.');
    if (p.fixed.some((r) => r.name === 'text')) problems.push('Remove the fixed text: secure text replaces it.');
  }
  if (p.maxRecords.trim() !== '') {
    const n = Number(p.maxRecords);
    if (!/^\d+$/.test(p.maxRecords.trim()) || n < 1 || n > MAX_RECORDS_LIMIT) problems.push(`Max records per call must be a whole number from 1 to ${MAX_RECORDS_LIMIT.toLocaleString()}.`);
  }
  return problems;
}

/**
 * The definition-backed fields of the tool editor.
 * @param props The current pin values, a change callback and whether the editor is read-only.
 * @returns The connection select, the operation select, the cap field and the read-only credential names.
 * @remarks
 * Steps:
 * 1. List connections and offer those that are not archived and have an Active revision.
 * 2. Choosing one reads its detail (the Active revision's credential names and cap) and its definition (the latest published version id), then replaces the pin: version, connection, cleared operation, copied credential names.
 * 3. Read the pinned version's manifest for the operation choices; an unreadable version shows a notice.
 * 4. The tool-level cap is optional; the connection's cap is shown as the ceiling.
 */
export function DefinitionToolSection({ values, onChange, readOnly }: { values: PinValues; onChange(patch: Partial<PinValues>): void; readOnly: boolean }) {
  const { connectionsClient, connectorDefinitionsClient, connectorOperationsClient } = useClients();
  const connections = useHubLoad(() => connectionsClient.listConnections(), [connectionsClient]);
  const [resolving, setResolving] = useState(false);
  const [resolveError, setResolveError] = useState<string | null>(null);
  const [ceiling, setCeiling] = useState<number | null>(null);
  const pinned = values.definitionVersionId;
  const isBrowser = values.engine === BROWSER_ENGINE;
  const version = useHubLoad(() => (pinned ? connectorDefinitionsClient.getVersion(pinned) : Promise.resolve(null)), [connectorDefinitionsClient, pinned]);
  // Browser path: the operations come from the catalog (a Planned one is listed but cannot be chosen), and the start host from the connection's Active revision.
  const browserOps = useHubLoad(() => (isBrowser ? connectorOperationsClient.listOperations(BROWSER_CONNECTOR_TYPE) : Promise.resolve([])), [connectorOperationsClient, isBrowser]);
  const browserConnection = useHubLoad(() => (isBrowser && values.connectionId !== '' ? connectionsClient.getConnection(values.connectionId) : Promise.resolve(null)), [connectionsClient, isBrowser, values.connectionId]);
  const browserOperationList = browserOps.state.status === 'ready' ? pickableOperations(browserOps.state.data) : [];
  const browserOperation = browserOperationList.find((o) => o.operationKey === values.operationKey);
  const startHost = browserConnection.state.status === 'ready' && browserConnection.state.data ? allowedHostOf(browserConnection.state.data.revisions.find((r) => r.status === 'Active')?.baseUrl) : '';
  const operations = isBrowser ? [] : version.state.status === 'ready' && version.state.data ? readOperationChoices(version.state.data.manifestJson) : [];
  const secure = isBrowser && !!values.secureField;
  const declared = isBrowser
    ? browserOperation ? readSchemaParameters(browserOperation.inputSchemaJson) : []
    : version.state.status === 'ready' && version.state.data && values.operationKey !== '' ? readOperationParameters(version.state.data.manifestJson, values.operationKey) : [];
  const fixedNames = new Set(values.fixed.map((r) => r.name));
  const credentialNames = !isBrowser && version.state.status === 'ready' && version.state.data ? readCredentialParameterNames(version.state.data.manifestJson) : [];
  const credentialLower = new Set(credentialNames.map((n) => n.toLowerCase()));
  const offered = declared.filter((p) => !fixedNames.has(p.name) && !credentialLower.has(p.name.toLowerCase()) && !(secure && p.name === 'text'));
  const canTypeSecure = isBrowser && values.operationKey === SECURE_TEXT_OPERATION;
  const fixedProblems = validateFixed(values.fixed, declared, credentialNames).filter((p) => p.includes('carries the connector'));
  const [toFix, setToFix] = useState('');
  const usable = connections.state.status === 'ready' ? connections.state.data.filter((c) => !c.isArchived && c.activeRevisionId) : [];
  const stored = connections.state.status === 'ready' ? connections.state.data.find((c) => c.connectionId === values.connectionId) : undefined;

  /** Pins the chosen connection. */
  async function chooseConnection(id: string) {
    setResolveError(null);
    if (id === '') {
      onChange({ connectionId: '', definitionVersionId: '', operationKey: '', credentialTargetType: '', credentialScopeName: '', fixed: [], engine: '', secureField: '' });
      return;
    }
    setResolving(true);
    try {
      const detail = await connectionsClient.getConnection(id);
      const active = detail.revisions.find((r) => r.status === 'Active');
      const def = await connectorDefinitionsClient.getDefinition(detail.connection.definitionId);
      setCeiling(active?.maxRecordsPerCall ?? null);
      onChange({
        connectionId: id,
        definitionVersionId: def.definition.latestPublishedVersionId ?? '',
        operationKey: '',
        fixed: [],
        engine: def.definition.engine,
        secureField: '',
        credentialTargetType: active?.credentialTargetType ?? '',
        credentialScopeName: active?.credentialScopeName ?? '',
      });
    } catch {
      setResolveError('Could not read that connection, so nothing was changed. Try again.');
    } finally {
      setResolving(false);
    }
  }

  return (
    <div className="flex flex-col gap-4" data-testid="definition-tool-section">
      <div>
        <label className="field-label" htmlFor="tool-connection">
          Connection
        </label>
        {connections.state.status === 'loading' ? (
          <select id="tool-connection" className="field-input" disabled value="">
            <option value="">Loading connections…</option>
          </select>
        ) : (
          <select id="tool-connection" className="field-input" value={values.connectionId} disabled={readOnly || resolving} onChange={(e) => void chooseConnection(e.target.value)}>
            <option value="">Choose a connection</option>
            {values.connectionId !== '' && !usable.some((c) => c.connectionId === values.connectionId) && <option value={values.connectionId}>{stored ? `${stored.name} (not usable now)` : 'The connection this tool uses'}</option>}
            {usable.map((c) => (
              <option key={c.connectionId} value={c.connectionId}>{`${c.name} (${c.definitionKey})`}</option>
            ))}
          </select>
        )}
        <HubLoadNotice loading={false} error={connections.state.status === 'error' ? connections.state.error : null} noun="connections" onRetry={connections.reload} />
        {connections.state.status === 'ready' && usable.length === 0 && <p className="mt-1 text-xs text-ink-muted">No connection has an Active revision yet. Create one in Connectors, then have a second person activate it.</p>}
        <p className="mt-1 text-xs text-ink-muted">Only connections with an Active revision are listed: a tool cannot run against any other.</p>
        {resolveError && <p className="mt-1 text-xs text-danger">{resolveError}</p>}
      </div>

      {values.connectionId !== '' && values.definitionVersionId === '' && !resolving && (
        <Alert tone="warning">The definition of this connection has no published version, so a tool cannot pin it yet.</Alert>
      )}

      {values.connectionId !== '' && values.definitionVersionId !== '' && (
        <div>
          <label className="field-label" htmlFor="tool-def-operation">
            Operation
          </label>
          {isBrowser ? (
            browserOps.state.status === 'loading' ? (
              <select id="tool-def-operation" className="field-input" disabled value="">
                <option value="">Loading operations…</option>
              </select>
            ) : (
              <select id="tool-def-operation" className="field-input" value={values.operationKey} disabled={readOnly} onChange={(e) => onChange({ operationKey: e.target.value, fixed: [], secureField: '' })}>
                <option value="">Choose an operation</option>
                {values.operationKey !== '' && !browserOperation && <option value={values.operationKey}>{`${values.operationKey} (not in the catalog)`}</option>}
                {browserOperationList.map((o) => (
                  <option key={o.operationKey} value={o.operationKey} disabled={o.status !== 'Available'}>
                    {o.status === 'Available' ? `${o.displayName} (${o.operationKey})` : `${o.displayName} (${o.operationKey}) - Planned: cannot run yet`}
                  </option>
                ))}
              </select>
            )
          ) : version.state.status === 'loading' ? (
            <select id="tool-def-operation" className="field-input" disabled value="">
              <option value="">Loading operations…</option>
            </select>
          ) : (
            <select id="tool-def-operation" className="field-input" value={values.operationKey} disabled={readOnly} onChange={(e) => onChange({ operationKey: e.target.value, fixed: [] })}>
              <option value="">Choose an operation</option>
              {values.operationKey !== '' && !operations.some((o) => o.key === values.operationKey) && <option value={values.operationKey}>{`${values.operationKey} (not in this version)`}</option>}
              {operations.map((o) => (
                <option key={o.key} value={o.key}>{`${o.displayName} (${o.key})`}</option>
              ))}
            </select>
          )}
          {isBrowser ? (
            <>
              <HubLoadNotice loading={false} error={browserOps.state.status === 'error' ? browserOps.state.error : null} noun="the browser operations" onRetry={browserOps.reload} />
              <p className="mt-1 text-xs text-ink-muted">The browser operations the platform can run. Planned ones are listed for reference and cannot be chosen.</p>
              {browserOperation && <p className="mt-1 text-xs text-ink-soft">{browserOperation.description}</p>}
            </>
          ) : (
            <>
              <HubLoadNotice loading={false} error={version.state.status === 'error' ? version.state.error : null} noun="the definition version" onRetry={version.reload} />
              <p className="mt-1 text-xs text-ink-muted">The operations of the pinned, published definition version. They only read data.</p>
            </>
          )}
        </div>
      )}

      {values.operationKey !== '' && (
        <fieldset className="flex flex-col gap-2" disabled={readOnly} data-testid="fixed-parameters">
          <legend className="field-label">Fixed parameters (optional)</legend>
          <p className="text-xs text-ink-muted">A fixed parameter always has the value you set here. It is not offered to the model, which cannot change it. Never enter a secret: the server refuses a value that looks like one.</p>
          <p className="text-xs text-ink-muted">Fixed parameters are not secret storage. A fixed parameter can never be the one that carries the connector's credential (the API key header or query parameter, or Authorization). The credential comes from the connection's credential scope in the vault.</p>
          {fixedProblems.map((p) => (
            <Alert key={p} tone="danger" title="Fixed parameter not allowed">
              {p}
            </Alert>
          ))}
          {values.fixed.map((row) => {
            const d = declared.find((p) => p.name === row.name);
            const type = d?.type ?? row.type;
            const id = `fixed-${row.name}`;
            const setValue = (value: string) => onChange({ fixed: values.fixed.map((r) => (r.name === row.name ? { ...r, value } : r)) });
            return (
              <div key={row.name} className="flex flex-wrap items-center gap-2">
                <label className="font-mono text-sm" htmlFor={id}>{row.name}</label>
                <span className="rounded-sm border border-line px-1 text-xs text-ink-soft">fixed</span>
                {type === 'boolean' ? (
                  <select id={id} className="field-input max-w-xs" value={row.value} onChange={(e) => setValue(e.target.value)}>
                    <option value="true">true</option>
                    <option value="false">false</option>
                  </select>
                ) : d && d.enumValues.length > 0 ? (
                  <select id={id} className="field-input max-w-xs" value={row.value} onChange={(e) => setValue(e.target.value)}>
                    <option value="">Choose a value</option>
                    {d.enumValues.map((v) => (
                      <option key={v} value={v}>{v}</option>
                    ))}
                  </select>
                ) : (
                  <input id={id} className="field-input max-w-xs" inputMode={type === 'string' ? undefined : 'decimal'} value={row.value} onChange={(e) => setValue(e.target.value)} />
                )}
                <span className="text-xs text-ink-muted">{type}</span>
                {!readOnly && (
                  <Button size="sm" variant="ghost" aria-label={`Remove fixed parameter ${row.name}`} onClick={() => onChange({ fixed: values.fixed.filter((r) => r.name !== row.name) })}>
                    Remove
                  </Button>
                )}
              </div>
            );
          })}
          {!readOnly && offered.length > 0 && (
            <div className="flex flex-wrap items-center gap-2">
              <label className="sr-only" htmlFor="fix-parameter-pick">Parameter to fix</label>
              <select id="fix-parameter-pick" className="field-input max-w-xs" value={toFix} onChange={(e) => setToFix(e.target.value)}>
                <option value="">Choose a parameter to fix</option>
                {offered.map((p) => (
                  <option key={p.name} value={p.name}>{`${p.name} (${p.type})`}</option>
                ))}
              </select>
              <Button
                size="sm"
                variant="secondary"
                disabled={toFix === ''}
                onClick={() => {
                  const p = declared.find((x) => x.name === toFix);
                  if (!p) return;
                  onChange({ fixed: [...values.fixed, { name: p.name, type: p.type, value: p.type === 'boolean' ? 'true' : '' }] });
                  setToFix('');
                }}
              >
                Fix this parameter
              </Button>
            </div>
          )}
          {declared.length === 0 && version.state.status === 'ready' && values.fixed.length === 0 && <p className="text-xs text-ink-muted">This operation declares no parameters to fix.</p>}
        </fieldset>
      )}

      {canTypeSecure && (
        <fieldset className="flex flex-col gap-2 rounded-md border border-line bg-surface-2 p-3" disabled={readOnly} data-testid="secure-text">
          <legend className="field-label">Secure text (from a credential scope)</legend>
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={secure} onChange={(e) => onChange({ secureField: e.target.checked ? 'password' : '', fixed: e.target.checked ? values.fixed.filter((r) => r.name !== 'text') : values.fixed })} />
            Type a secure value from the connection&apos;s credential scope instead of text from the model
          </label>
          {secure && (
            <>
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div>
                  <label className="field-label" htmlFor="secure-scope">
                    Credential scope
                  </label>
                  <select id="secure-scope" className="field-input" value={values.credentialScopeName} disabled>
                    <option value={values.credentialScopeName}>{values.credentialScopeName === '' ? 'The connection names no scope' : `${values.credentialTargetType}/${values.credentialScopeName}`}</option>
                  </select>
                </div>
                <div>
                  <label className="field-label" htmlFor="secure-field">
                    Credential field
                  </label>
                  <select id="secure-field" className="field-input" value={values.secureField} onChange={(e) => onChange({ secureField: e.target.value === 'username' ? 'username' : 'password' })}>
                    <option value="username">Username</option>
                    <option value="password">Password</option>
                  </select>
                </div>
              </div>
              {values.credentialScopeName === '' && <Alert tone="warning">The connection names no credential scope, so secure text cannot be used. Give the connection a credential scope first.</Alert>}
              <p className="text-xs text-ink-soft" data-testid="secure-host-note">
                {startHost !== ''
                  ? `The value is typed only on a page whose host is ${startHost}, this connection's start host, checked at the moment of typing. On any other host, or inside a frame from another origin, the step is refused.`
                  : "The value is typed only on a page whose host is this connection's start host, checked at the moment of typing. On any other host, or inside a frame from another origin, the step is refused."}
              </p>
            </>
          )}
          <p className="text-xs text-ink-muted">The scope is the connection&apos;s own and cannot be changed here. The model never supplies the value or the reference. The secret itself is never shown or entered on this screen, and it is masked in screenshots and left out of traces.</p>
        </fieldset>
      )}

      {isBrowser && browserOperation && (
        <div data-testid="model-schema">
          <h4 className="field-label">What the model can supply (closed schema)</h4>
          <pre className="max-h-64 overflow-auto rounded-md border border-line bg-surface-2 p-2 font-mono text-xs text-ink" aria-label="Closed schema offered to the model">
            {previewModelSchema(browserOperation.inputSchemaJson, values.fixed.map((r) => r.name), secure)}
          </pre>
          <p className="mt-1 text-xs text-ink-muted">Fixed parameters and secure text are removed, and no other property is accepted. The server builds the final schema when you save.</p>
        </div>
      )}

      <div className="max-w-xs">
        <label className="field-label" htmlFor="tool-max-records">
          Max records per call (optional, 1 to 1,000)
        </label>
        <input id="tool-max-records" className="field-input" inputMode="numeric" value={values.maxRecords} disabled={readOnly} onChange={(e) => onChange({ maxRecords: e.target.value })} />
        <p className="mt-1 text-xs text-ink-muted">{`Empty means the connection's cap${ceiling !== null ? ` (${ceiling.toLocaleString()})` : ''}. A tool can lower the cap, never raise it above the connection's.`}</p>
      </div>

      {values.connectionId !== '' && (
        <p className="text-xs text-ink-soft" data-testid="pin-credential">
          {values.credentialScopeName !== ''
            ? `Credential scope copied from the connection: ${values.credentialTargetType}/${values.credentialScopeName}. It is a name only; the secret is never shown here.`
            : 'The connection names no credential scope, so this tool uses none.'}
        </p>
      )}
    </div>
  );
}
