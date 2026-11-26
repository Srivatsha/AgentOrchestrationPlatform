/**
 * File: wizardModel.ts
 * Added 2026-11-19 (build-connection-wizard). The pure logic behind the connection wizard, with no React and no I/O:
 * the five steps, the Details form's values and checks (drawn from the type's form SCHEMA, never from per-type code),
 * the mapping of those values and the Discover choices to the wizard save body, the reading of a sample-request
 * proposal and of an imported manifest into operations the user can tick, the choice of the test kind, and the exact
 * plain sentences of the design (threat model connection-wizard.md 5.1.4 and 5.3) for a credential that was not sent.
 * Updated 2026-11-26 (build-browser-connection-wizard): a Sign-in step after Details for Browser, SQL Server and Mailbox, Discover skipped for Browser (`stepsFor`).
 * Nothing here can hold a secret: a credential is a scope NAME, a proposal holds names and types only.
 */
import type {
  ConnectionFormField,
  ConnectionTypeCard,
  SubmissionView,
  WizardOperationInput,
  WizardSaveInput,
  WizardTestRequest,
} from '@/shared/api/IConnectionWizardClient';
import type { ConnectionTest } from '@/shared/api/IConnectorFrameworkClient';
import { parseManifestObject, stringifyManifest } from '../manifestForm';
import { adapterFor, type DiscoverySelection } from './typeAdapters';

/** Every wizard step, in order. A type uses the steps it needs (see `stepsFor`): Sign-in only for Browser, SQL Server and Mailbox, and no Discover for Browser. */
export const WIZARD_STEPS = [
  { id: 'type', label: 'Type' },
  { id: 'details', label: 'Details' },
  { id: 'signin', label: 'Sign-in' },
  { id: 'test', label: 'Test' },
  { id: 'discover', label: 'Discover' },
  { id: 'review', label: 'Review' },
] as const;

/** One step id. */
export type WizardStepId = (typeof WIZARD_STEPS)[number]['id'];

/** The engines that sign in with a saved login picked by name in the Sign-in step (the credential-scope field moves out of Details). REST keeps its picker in Details. */
const SIGN_IN_ENGINES: readonly string[] = ['Browser', 'Relational', 'Mailbox'];

/**
 * Says whether a type has a Sign-in step.
 * @param card The chosen type card (or null).
 * @returns True for Browser, SQL Server and Mailbox.
 */
export function usesSignIn(card: Pick<ConnectionTypeCard, 'engine'> | null | undefined): boolean {
  return !!card?.engine && SIGN_IN_ENGINES.includes(card.engine);
}

/**
 * Lists the steps a type goes through.
 * @param card The chosen type card (null before one is chosen: the REST steps).
 * @returns The steps in order: Sign-in only when the type signs in with a saved login, Discover unless the engine's adapter skips it (Browser).
 */
export function stepsFor(card: Pick<ConnectionTypeCard, 'engine'> | null | undefined): readonly (typeof WIZARD_STEPS)[number][] {
  const signIn = usesSignIn(card);
  const discover = !adapterFor(card)?.skipsDiscover;
  return WIZARD_STEPS.filter((s) => (s.id !== 'signin' || signIn) && (s.id !== 'discover' || discover));
}

/** How the connection signs in, chosen in the Sign-in step. */
export type SignInChoice = 'saved' | 'add' | 'none';

/**
 * Checks the Sign-in step before the wizard moves on.
 * @param card The chosen type card.
 * @param choice The radio choice.
 * @param scope The scope name of the chosen or just-added login ('' when none).
 * @returns A plain sentence when the step is not finished, or null. Only Browser may go on with "No sign-in"; SQL Server and Mailbox need a login.
 */
export function signInProblem(card: Pick<ConnectionTypeCard, 'engine'>, choice: SignInChoice, scope: string): string | null {
  if (choice === 'none') return card.engine === 'Browser' ? null : 'This connection needs a login. Choose a saved login or add one.';
  if (scope.trim() !== '') return null;
  return choice === 'add' ? 'Save the login first, or choose a saved login.' : 'Choose a saved login, or add one.';
}

/** The Details form values by field name (all text; a boolean is "true" or "false"). */
export type DetailsValues = Record<string, string>;

/** The key of the placeholder item a relational Draft carries until Discover (the server refuses to submit it). */
export const PENDING_DISCOVERY_KEY = 'pending_discovery';

/** The plain sentence shown when a relational connection has no table or view chosen yet. */
export const CHOOSE_ITEM_MESSAGE = 'Choose at least one table or view in Discover';

/**
 * Says whether a relational connection has a real readable item (anything but the placeholder).
 * @param keys The operation keys of its definition.
 * @returns True when at least one key is not the pending_discovery placeholder.
 */
export function hasRealReadableItem(keys: readonly string[]): boolean {
  return keys.some((k) => k !== PENDING_DISCOVERY_KEY);
}

/** How a picked credential is sent, chosen in Details for an HTTP type (the manifest auth block). */
export interface AuthChoice {
  /** bearer, basic or apiKey. */
  type: 'bearer' | 'basic' | 'apiKey';
  /** For apiKey: the header name. */
  headerName: string;
}

/** The default sign-in style when a credential is picked. */
export const DEFAULT_AUTH: AuthChoice = { type: 'bearer', headerName: 'X-Api-Key' };

/**
 * Builds the starting form values of a type.
 * @param fields The type's schema fields.
 * @returns One entry per field: its default or empty text.
 */
export function initialValues(fields: readonly ConnectionFormField[]): DetailsValues {
  const values: DetailsValues = {};
  for (const f of fields) values[f.name] = f.defaultValue ?? (f.type === 'boolean' ? 'false' : '');
  return values;
}

/**
 * Checks the Details form against its schema.
 * @param fields The type's schema fields.
 * @param values The current values.
 * @param card The chosen type card; when its engine has an adapter, hidden fields are skipped and the adapter's extra checks are added.
 * @returns A problem sentence per field that is wrong (empty when the form is fine), keyed by field name.
 * @remarks Steps: a required field must have text; a url field must be an absolute http(s) address with no user name or password in it; an integer field must be a whole number (and 1 to 1,000 for the record cap); a select value must be one of its options.
 */
export function validateDetails(fields: readonly ConnectionFormField[], values: DetailsValues, card?: Pick<ConnectionTypeCard, 'engine'> | null): Record<string, string> {
  const problems: Record<string, string> = {};
  const adapter = adapterFor(card);
  for (const f of fields) {
    if (adapter && !adapter.isFieldVisible(f.name, values)) continue;
    // A type with a Sign-in step asks for its login there, not in Details.
    if (f.type === 'credential-scope' && usesSignIn(card)) continue;
    const v = (values[f.name] ?? '').trim();
    if (v === '') {
      if (f.required) problems[f.name] = `${f.label} is required.`;
      continue;
    }
    if (f.type === 'url') {
      try {
        const u = new URL(v);
        if (u.protocol !== 'https:' && u.protocol !== 'http:') problems[f.name] = `${f.label} must start with https://.`;
        else if (u.username !== '' || u.password !== '') problems[f.name] = `${f.label} must not contain a user name or password. Pick a credential instead.`;
      } catch {
        problems[f.name] = `${f.label} must be a full address such as https://api.example.com/v1.`;
      }
    } else if (f.type === 'integer') {
      const n = Number(v);
      if (!Number.isInteger(n) || n < 1) problems[f.name] = `${f.label} must be a whole number of 1 or more.`;
      else if (f.name === 'maxRecords' && n > 1000) problems[f.name] = `${f.label} must be 1,000 or less.`;
    } else if (f.type === 'select' && f.options && !f.options.includes(v)) {
      problems[f.name] = `${f.label} must be one of the listed choices.`;
    }
  }
  return adapter ? { ...problems, ...adapter.validate(values) } : problems;
}

/** The Operation rows the user has chosen so far (typed, ticked from a proposal or ticked from an import). */
export interface ChosenOperation extends WizardOperationInput {
  /** Where it came from, for the Review summary. */
  source: 'sample' | 'import' | 'manual';
}

/**
 * Builds the wizard save body.
 * @param card The chosen type card.
 * @param values The Details values.
 * @param auth How a picked credential is sent (used only when a scope is picked and the type is an HTTP type).
 * @param operations The chosen operations (empty while still on Details).
 * @param manifest An imported manifest text used INSTEAD of generated operations, or null.
 * @param discovery A data engine's finished Discover job and ticked keys, or null (used only by a type with an adapter).
 * @returns The save body.
 * @remarks
 * Steps:
 * 1. The well-known fields go to their save fields: name, description, baseUrl, scope (credential scope NAME, with the target type from the engine), maxRecords.
 * 2. Every other schema field (a database's server, port, database name) is sent in `parameters` as text, with integers as numbers.
 * 3. The auth block is sent only when a credential is picked.
 * 4. Operations are sent as the generator's input; an imported manifest is sent as `manifest` and no operations.
 * 5. A data engine with an adapter (SQL Server) sends name, description, the credential scope and the adapter's own members (`relational`, then `discovery` after Discover) and no baseUrl, parameters, operations or manifest.
 */
export function toSaveInput(card: ConnectionTypeCard, values: DetailsValues, auth: AuthChoice, operations: readonly ChosenOperation[], manifest: string | null, discovery: DiscoverySelection | null = null): WizardSaveInput {
  const adapter = adapterFor(card);
  if (adapter) {
    const picked = (values.scope ?? '').trim();
    return {
      typeKey: card.typeKey,
      name: (values.name ?? '').trim(),
      description: (values.description ?? '').trim(),
      credentialTargetType: picked ? adapter.scopeTargetType : null,
      credentialScopeName: picked || null,
      ...adapter.toSaveBody(values, discovery),
    };
  }
  const fields = card.formSchema?.fields ?? [];
  const known = new Set(['name', 'description', 'baseUrl', 'scope', 'maxRecords', 'testPath']);
  const parameters: Record<string, unknown> = {};
  for (const f of fields) {
    if (known.has(f.name)) continue;
    const v = (values[f.name] ?? '').trim();
    if (v === '') continue;
    parameters[f.name] = f.type === 'integer' ? Number(v) : f.type === 'boolean' ? v === 'true' : v;
  }
  const scope = (values.scope ?? '').trim();
  const body: WizardSaveInput = {
    typeKey: card.typeKey,
    name: (values.name ?? '').trim(),
    description: (values.description ?? '').trim(),
    baseUrl: (values.baseUrl ?? '').trim(),
    credentialTargetType: scope ? (card.engine === 'Relational' ? 'Relational' : 'HttpApi') : null,
    credentialScopeName: scope || null,
    maxRecordsPerCall: values.maxRecords ? Number(values.maxRecords) : null,
    parameters,
  };
  if (scope && card.engine === 'HttpApi') {
    body.auth = auth.type === 'apiKey' ? { type: 'apiKey', placement: 'header', name: auth.headerName.trim() } : { type: auth.type };
  }
  if (manifest) body.manifest = JSON.parse(manifest) as unknown;
  else body.operations = operations.map(({ source: _source, ...op }) => op);
  return body;
}

/**
 * Picks the test the Test step requests.
 * @param card The chosen type card.
 * @param values The Details values.
 * @param revisionId The saved Draft revision.
 * @returns A test-request body: a read-only test request when the form has a test path, else reachability.
 */
export function testRequestFor(card: ConnectionTypeCard, values: DetailsValues, revisionId: string): WizardTestRequest {
  const path = (values.testPath ?? '').trim();
  if (card.test?.kind === 'testRequest' && path !== '') return { revisionId, kind: 'testRequest', method: 'GET', path };
  return { revisionId, kind: 'reachability' };
}

/** The sentence for a credential that was not sent because its destination is not an approved connection's (binding rule, 2026-11-25). */
export function hostNotAllowedMessage(scope: string | null | undefined): string {
  return `The credential ${scope ?? 'for this scope'} was not sent: it goes only to the server of a connection a second person approved. Submit this revision for approval to test with the login, or, if it is already approved for a different server, get this revision approved first or test without the login.`;
}

/**
 * The credential sentence to show for a finished test, or null when there is nothing to say.
 * @param test A finished test.
 * @param scope The credential scope name of the tested revision, when known.
 * @returns The sentence: the server's own when sent, else the binding sentence for HostNotAllowed (and the retired NoAllowedHosts of old rows); "used" and "failed" have their own words.
 */
export function credentialSentence(test: ConnectionTest, scope: string | null | undefined): string | null {
  if (test.credentialMessage) return test.credentialMessage;
  if (test.credentialMode === 'HostNotAllowed') return hostNotAllowedMessage(scope);
  if (test.credentialMode === 'NoAllowedHosts') return hostNotAllowedMessage(scope);
  if (test.credentialMode === 'Used') return `The credential ${scope ?? ''} was sent to this server, the destination of the approved connection.`.replace('  ', ' ');
  if (test.credentialMode === 'CredentialFailed') return 'The platform could not deliver the credential for this test, so the call was not made with it. An Admin can see the reason in the audit.';
  return null;
}

/** One operation a sample request proposes. */
export interface Proposal {
  method: string;
  path: string;
  pathParameters: { name: string; type: string }[];
  queryParameters: { name: string; type: string }[];
  /** True when the Runner could read a JSON body, so a response shape exists. */
  hasResponseShape: boolean;
}

/**
 * Reads the Runner's proposal text.
 * @param json The test's `proposalJson`.
 * @returns The proposal, or null when it is missing or not what is expected.
 */
export function parseProposal(json: string | null | undefined): Proposal | null {
  if (!json) return null;
  try {
    const p = JSON.parse(json) as Record<string, unknown>;
    if (typeof p.path !== 'string') return null;
    const list = (v: unknown) => (Array.isArray(v) ? v.filter((x): x is { name: string; type: string } => typeof x === 'object' && x !== null && typeof (x as { name?: unknown }).name === 'string').map((x) => ({ name: x.name, type: typeof x.type === 'string' ? x.type : 'string' })) : []);
    return { method: p.method === 'HEAD' ? 'HEAD' : 'GET', path: p.path, pathParameters: list(p.pathParameters), queryParameters: list(p.queryParameters), hasResponseShape: typeof p.responseSchema === 'object' && p.responseSchema !== null };
  } catch {
    return null;
  }
}

/**
 * Makes an operation key from a path.
 * @param method GET or HEAD.
 * @param path The path template.
 * @returns A key matching `^[a-z][a-z0-9_]{1,63}$`, such as `get_orders_p1`.
 */
export function operationKeyFor(method: string, path: string): string {
  const words = path.toLowerCase().replace(/[{}]/g, '').split(/[^a-z0-9]+/).filter(Boolean);
  const key = [method.toLowerCase(), ...(words.length ? words : ['root'])].join('_').slice(0, 64);
  return /^[a-z]/.test(key) ? key : `op_${key}`.slice(0, 64);
}

/**
 * Turns a proposal into an operation row.
 * @param p The proposal.
 * @returns The operation with a generated key and display name; the user can change both.
 */
export function proposalToOperation(p: Proposal): ChosenOperation {
  const key = operationKeyFor(p.method, p.path);
  return {
    key,
    displayName: `${p.method} ${p.path}`,
    category: 'General',
    description: `${p.method} ${p.path}`,
    method: p.method,
    path: p.path,
    recordsPath: '',
    parameters: [
      ...p.pathParameters.map((x) => ({ name: x.name, in: 'path' as const, type: x.type, required: true })),
      ...p.queryParameters.map((x) => ({ name: x.name, in: 'query' as const, type: x.type, required: false })),
    ],
    source: 'sample',
  };
}

/** A key a user may type or edit for an operation. */
export const OPERATION_KEY_PATTERN = /^[a-z][a-z0-9_]{1,63}$/;

/**
 * Checks the chosen operations.
 * @param operations The rows.
 * @returns Problem sentences (empty when fine): a bad or repeated key, a method other than GET or HEAD, a path that does not start with `/`.
 */
export function validateOperations(operations: readonly ChosenOperation[]): string[] {
  const problems: string[] = [];
  const seen = new Set<string>();
  for (const o of operations) {
    if (!OPERATION_KEY_PATTERN.test(o.key)) problems.push(`"${o.key || '(empty)'}" is not a valid key: lowercase letters, digits and underscores, starting with a letter, 2 to 64 characters.`);
    else if (seen.has(o.key)) problems.push(`The key "${o.key}" is used twice.`);
    seen.add(o.key);
    if (o.method !== 'GET' && o.method !== 'HEAD') problems.push(`${o.key}: only GET and HEAD are allowed.`);
    if (!o.path.startsWith('/')) problems.push(`${o.key}: the path must start with /.`);
    if (o.displayName.trim() === '') problems.push(`${o.key}: give it a name.`);
  }
  return problems;
}

/** An operation read out of an imported manifest. */
export interface ManifestOperationRow {
  key: string;
  displayName: string;
  method: string;
  path: string;
  /** A data engine's operation kind (readTable, describeSchema), or empty for an HTTP operation. */
  kind: string;
  /** A data engine's table or view as `schema.name`, or empty. */
  object: string;
}

/**
 * Lists the operations of a manifest text.
 * @param manifestJson The manifest.
 * @returns One row per operation (none when the text is not a manifest).
 */
export function manifestOperationRows(manifestJson: string): ManifestOperationRow[] {
  const manifest = parseManifestObject(manifestJson);
  const ops = manifest && Array.isArray(manifest.operations) ? manifest.operations : [];
  return ops
    .filter((o): o is Record<string, unknown> => typeof o === 'object' && o !== null)
    .map((o) => {
      const http = typeof o.http === 'object' && o.http !== null ? (o.http as Record<string, unknown>) : {};
      const obj = typeof o.object === 'object' && o.object !== null ? (o.object as Record<string, unknown>) : null;
      return {
        key: String(o.key ?? ''),
        displayName: String(o.displayName ?? o.key ?? ''),
        method: String(http.method ?? 'GET'),
        path: String(http.path ?? ''),
        kind: typeof o.kind === 'string' ? o.kind : '',
        object: obj ? `${String(obj.schema ?? 'dbo')}.${String(obj.name ?? '')}` : '',
      };
    });
}

/**
 * Keeps only the ticked operations of a manifest.
 * @param manifestJson The imported manifest.
 * @param keys The operation keys that stay.
 * @returns The manifest text with the other operations removed.
 */
export function keepManifestOperations(manifestJson: string, keys: ReadonlySet<string>): string {
  const manifest = parseManifestObject(manifestJson);
  if (!manifest || !Array.isArray(manifest.operations)) return manifestJson;
  return stringifyManifest({ ...manifest, operations: manifest.operations.filter((o) => typeof o === 'object' && o !== null && keys.has(String((o as Record<string, unknown>).key))) });
}

/**
 * Says whether a sample URL sits under the base URL (the server checks too; this saves a round trip).
 * @param base The base URL.
 * @param sample The pasted URL.
 * @returns True when scheme, host and port match and the sample's path starts with the base path.
 */
export function isUnderBase(base: string, sample: string): boolean {
  try {
    const b = new URL(base);
    const s = new URL(sample);
    const basePath = b.pathname.replace(/\/+$/, '');
    return b.origin === s.origin && (s.pathname === basePath || s.pathname.startsWith(`${basePath}/`) || basePath === '');
  } catch {
    return false;
  }
}

/** Plain sentences for the codes an import-by-URL job can finish with. */
export function describeImportOutcome(code: string | null): string {
  const text: Record<string, string> = {
    IMPORT_TOO_LARGE: 'The file at that link is larger than 2 MiB, so nothing was imported.',
    IMPORT_CONTENT_TYPE: 'The link did not return a JSON or YAML document.',
    REDIRECT_NOT_FOLLOWED: 'The link redirected somewhere else. Redirects are not followed: use the final address.',
    HOST_NOT_ALLOWED: "The platform refuses this address: cloud metadata, link-local, the platform's own servers, and loopback outside Development are always refused. Use another link, or upload the file instead.",
    IMPORT_URL_SIGNED: 'Signed or credentialed links are not accepted; upload the file instead.',
  };
  return (code && text[code]) || 'The platform could not read a spec from that link. Check the address, or upload the file instead.';
}

/** One person in the approver's "Who worked on this" list. */
export interface ContributorLabel {
  userId: string;
  name: string;
  /** The first 8 characters of the user id. */
  shortId: string;
  /** True when the short id must be shown too: the name is "Unknown user" (or empty) or another person has the same name. */
  showId: boolean;
  /** True for the submitter. */
  submitted: boolean;
}

/**
 * Labels the contributors of a submission for display.
 * @param view The submission view.
 * @returns One label per person, in the server's order.
 * @remarks Steps: take the names the server sent (contributorNames, same order as the ids), or the ids alone from an older server; mark the submitter; show the short id as secondary text when the name is "Unknown user", empty, or shared by two or more people.
 */
export function contributorLabels(view: SubmissionView): ContributorLabel[] {
  const people = view.contributorNames && view.contributorNames.length > 0 ? view.contributorNames : view.contributors.map((userId) => ({ userId, displayName: '' }));
  const counts = new Map<string, number>();
  people.forEach((p) => counts.set(p.displayName, (counts.get(p.displayName) ?? 0) + 1));
  return people.map((p) => ({
    userId: p.userId,
    name: p.displayName || p.userId.slice(0, 8),
    shortId: p.userId.slice(0, 8),
    showId: p.displayName !== '' && (p.displayName === 'Unknown user' || (counts.get(p.displayName) ?? 0) > 1),
    submitted: p.userId === view.submission.submittedBy,
  }));
}
