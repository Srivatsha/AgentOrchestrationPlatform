/**
 * File: connectionWizardFixtures.tsx
 * Added 2026-11-19 (build-connection-wizard). Test-only fixtures and fake clients for the connection wizard, the approval
 * panel, and the connection tabs: type cards (REST available, a SQL Server card that plugs in
 * through the same schema, and coming-soon cards), a submission view, credential scopes, and one factory per client
 * interface (every method a `vi.fn`, overridable). Component tests fake these INTERFACES, never the network. No secret
 * appears in any fixture: credentials are scope NAMES only.
 */
import { fireEvent, screen } from '@testing-library/react';
import { vi, type Mock } from 'vitest';
import type {
  ConnectionTypeCard,
  CredentialScope,
  IConnectionWizardClient,
  ICredentialScopesClient,
  RelationalDetails,
  RelationalJob,
  SubmissionView,
} from '@/shared/api/IConnectionWizardClient';
import type { ICredentialLoginsClient, SavedLogin } from '@/shared/api/ICredentialLoginsClient';
import { CONN_ID, REV_2, connectionTest, registerWizardFakes } from './connectorFrameworkFixtures';

export const SUBMISSION_ID = '99999999-0000-0000-0000-000000000001';
export const ENTRY_ID = '88888888-0000-0000-0000-000000000001';

/** The REST card, as the server returns it. */
export const REST_CARD: ConnectionTypeCard = {
  typeKey: 'rest-api',
  displayName: 'REST API',
  group: 'Services',
  iconKey: 'rest-api',
  status: 'available',
  engine: 'HttpApi',
  provider: 'generic',
  formSchema: {
    fields: [
      { name: 'name', label: 'Name', type: 'text', required: true, defaultValue: null, options: null, helpText: 'A short name for this connection.' },
      { name: 'description', label: 'Description', type: 'text', required: false, defaultValue: null, options: null, helpText: null },
      { name: 'baseUrl', label: 'Base URL', type: 'url', required: true, defaultValue: null, options: null, helpText: "The API's address." },
      { name: 'scope', label: 'Credential', type: 'credential-scope', required: false, defaultValue: null, options: null, helpText: 'Pick a credential by name.' },
      { name: 'testPath', label: 'Test request path', type: 'text', required: false, defaultValue: null, options: null, helpText: null },
      { name: 'maxRecords', label: 'Records per call', type: 'integer', required: false, defaultValue: '1000', options: null, helpText: null },
    ],
    jsonSchema: '{}',
  },
  test: { kind: 'testRequest', description: 'The Runner sends one read-only request to the base URL.' },
  discover: [
    { key: 'sampleRequest', label: 'From a sample request', description: 'Paste a URL; the Runner calls it once.' },
    { key: 'importSpec', label: 'Import a spec', description: 'Upload an OpenAPI or Postman file, or give a link.' },
    { key: 'manual', label: 'Add manually', description: 'Describe the operations yourself.' },
  ],
};

/** The Browser card as the server returns it once the Runner reported the Browser engine (build-browser-connection-wizard). */
export const BROWSER_CARD: ConnectionTypeCard = {
  typeKey: 'browser',
  displayName: 'Browser (website)',
  group: 'Services',
  iconKey: 'browser',
  status: 'available',
  engine: 'Browser',
  provider: 'playwright',
  formSchema: {
    fields: [
      { name: 'name', label: 'Name', type: 'text', required: true, defaultValue: null, options: null, helpText: 'A short name for this connection.' },
      { name: 'description', label: 'Description', type: 'text', required: false, defaultValue: null, options: null, helpText: null },
      { name: 'startUrl', label: 'Start URL', type: 'url', required: true, defaultValue: null, options: null, helpText: 'The page the browser opens first. A login is typed only on this site.' },
      { name: 'sessionMode', label: 'Session mode', type: 'select', required: false, defaultValue: 'perRun', options: ['perRun', 'perNode'], helpText: null },
      { name: 'screenshotOnFailure', label: 'Screenshot on failure', type: 'boolean', required: false, defaultValue: 'true', options: null, helpText: null },
      { name: 'screenshotPerStep', label: 'Screenshot per step', type: 'boolean', required: false, defaultValue: null, options: null, helpText: null },
      { name: 'trace', label: 'Trace', type: 'boolean', required: false, defaultValue: null, options: null, helpText: null },
      { name: 'acceptDownloads', label: 'Accept downloads', type: 'boolean', required: false, defaultValue: 'false', options: null, helpText: null },
      { name: 'scope', label: 'Login', type: 'credential-scope', required: false, defaultValue: null, options: null, helpText: null },
    ],
    jsonSchema: '{}',
  },
  test: { kind: 'browserOpen', description: 'The Runner opens the start page once in a fresh browser, without any login, and reports whether it loaded.' },
  discover: [],
};

/** The SQL Server card as the server returns it once the Runner reported the Relational engine (part B). */
export const SQL_CARD: ConnectionTypeCard = {
  typeKey: 'sql-server',
  displayName: 'SQL Server',
  group: 'Databases',
  iconKey: 'sql-server',
  status: 'available',
  engine: 'Relational',
  provider: 'SqlServer',
  formSchema: {
    fields: [
      { name: 'name', label: 'Name', type: 'text', required: true, defaultValue: null, options: null, helpText: 'A short name for this connection, unique in your tenant.' },
      { name: 'description', label: 'Description', type: 'text', required: false, defaultValue: null, options: null, helpText: 'What this connection is for. It is read-only: tools can read, never write.' },
      { name: 'server', label: 'Server', type: 'text', required: true, defaultValue: null, options: null, helpText: "Host name or IP address of the database server." },
      { name: 'port', label: 'Port', type: 'integer', required: true, defaultValue: '1433', options: null, helpText: 'TCP port.' },
      { name: 'database', label: 'Database', type: 'text', required: true, defaultValue: null, options: null, helpText: 'The database to connect to.' },
      { name: 'encryptMode', label: 'Encryption', type: 'select', required: true, defaultValue: 'Mandatory', options: ['Mandatory', 'Strict', 'Optional'], helpText: 'Optional is only allowed in Development.' },
      { name: 'trustServerCertificate', label: 'Trust the server certificate', type: 'boolean', required: false, defaultValue: 'false', options: null, helpText: 'Skips certificate checks. Only allowed in Development.' },
      { name: 'readIntent', label: 'Read intent', type: 'boolean', required: false, defaultValue: 'true', options: null, helpText: 'Asks for a read-only replica where the server offers one.' },
      { name: 'costGuardMode', label: 'Query cost limit', type: 'select', required: false, defaultValue: 'Default', options: ['Default', 'Custom', 'Off'], helpText: 'Custom or Off is approved with the connection.' },
      { name: 'costGuardLimit', label: 'Custom cost limit', type: 'integer', required: false, defaultValue: null, options: null, helpText: 'Only with Custom: from 1 to 10,000.' },
      { name: 'scope', label: 'Database login', type: 'credential-scope', required: false, defaultValue: null, options: null, helpText: 'Pick a login by name.' },
    ],
    jsonSchema: '{}',
  },
  test: { kind: 'relationalTest', description: 'The Runner connects once with the vault-held login.' },
  discover: [{ key: 'tables', label: 'Tables and views', description: 'The Runner lists the tables and views the login can read.' }],
};

/** SQL Server details of a revision. */
export const SQL_DETAILS: RelationalDetails = { server: 'db.example.com', port: 1433, database: 'orders', encryptMode: 'Mandatory', trustServerCertificate: false, readIntent: true, costGuardMode: 'Default', costGuardLimit: null };

/** A finished relational Test job (OK) unless overridden. */
export function relationalJob(over: Partial<RelationalJob> = {}): RelationalJob {
  return { jobId: 'rj-1', connectionId: CONN_ID, revisionId: REV_2, kind: 'Test', status: 'Completed', outcomeCode: 'OK', message: null, warningCodes: [], elapsedMs: 42, objectCount: null, columnCount: null, truncated: null, items: null, ...over };
}

/** A finished Discover job with three tables and views. */
export function discoverJob(over: Partial<RelationalJob> = {}): RelationalJob {
  return relationalJob({
    jobId: 'rj-2',
    kind: 'Introspection',
    objectCount: 3,
    columnCount: 11,
    truncated: false,
    items: [
      { key: 'read_orders', displayName: 'Read orders', schema: 'dbo', object: 'orders', columnCount: 5, description: 'Reads rows from dbo.orders.' },
      { key: 'read_customers', displayName: 'Read customers', schema: 'dbo', object: 'customers', columnCount: 4, description: 'Reads rows from dbo.customers.' },
      { key: 'read_v_open', displayName: 'Read v_open', schema: 'sales', object: 'v_open', columnCount: 2, description: 'Reads rows from sales.v_open.' },
    ],
    ...over,
  });
}

/** The cards of the Type step: REST available, the rest coming soon. */
export const TYPE_CARDS: ConnectionTypeCard[] = [
  { typeKey: 'sql-server', displayName: 'SQL Server', group: 'Databases', iconKey: 'sql-server', status: 'comingSoon', engine: null, provider: null, formSchema: null, test: null, discover: [] },
  { typeKey: 'postgresql', displayName: 'PostgreSQL', group: 'Databases', iconKey: 'postgresql', status: 'comingSoon', engine: null, provider: null, formSchema: null, test: null, discover: [] },
  { typeKey: 'amazon-s3', displayName: 'Amazon S3', group: 'Files and storage', iconKey: 'amazon-s3', status: 'comingSoon', engine: null, provider: null, formSchema: null, test: null, discover: [] },
  REST_CARD,
  { typeKey: 'mcp', displayName: 'MCP server', group: 'Services', iconKey: 'mcp', status: 'comingSoon', engine: null, provider: null, formSchema: null, test: null, discover: [] },
];

/** A submission view: a new generated definition with two operations, one setting changed, a listed host and two contributors. */
export function submissionView(over: Partial<SubmissionView> = {}): SubmissionView {
  return {
    submission: {
      submissionId: SUBMISSION_ID,
      connectionId: CONN_ID,
      revisionId: REV_2,
      definitionVersionId: 'bbbbbbbb-0000-0000-0000-000000000009',
      manifestSha256: 'a'.repeat(64),
      revisionSha256: 'b'.repeat(64),
      submittedBy: 'u1000000-0000-0000-0000-000000000001',
      submittedAt: '2026-11-19T09:00:00Z',
      status: 'Pending',
      decidedBy: null,
      decidedAt: null,
    },
    changedSinceSubmitted: false,
    definition: {
      kind: 'changed',
      authBefore: 'none',
      authAfter: 'bearer',
      operations: [
        { key: 'list_orders', method: 'GET', path: '/orders', change: 'unchanged' },
        { key: 'get_order', method: 'GET', path: '/orders/{id}', change: 'added' },
        { key: 'old_thing', method: 'HEAD', path: '/old', change: 'removed' },
      ],
      manifestJson: '{"manifestVersion":1,"operations":[{"key":"get_order"}]}',
    },
    revision: [{ field: 'baseUrl', before: 'https://api.example.com/v1', after: 'https://api2.example.com/v1' }],
    credential: { scope: 'orders-read', host: 'api2.example.com:443', hostStatus: 'listed', text: 'Credential orders-read will be sent only to api2.example.com:443, the destination of this connection.' },
    contributors: ['u1000000-0000-0000-0000-000000000001', 'u2000000-0000-0000-0000-000000000002'],
    submitterName: 'Asha Rao',
    contributorNames: [
      { userId: 'u1000000-0000-0000-0000-000000000001', displayName: 'Asha Rao' },
      { userId: 'u2000000-0000-0000-0000-000000000002', displayName: 'Unknown user' },
    ],
    manifestSha256: 'a'.repeat(64),
    revisionSha256: 'b'.repeat(64),
    revisionRowVersion: '00000000000000D2',
    ...over,
  };
}

/** Two credential scopes for the picker. */
export const SCOPES: CredentialScope[] = [
  { targetType: 'HttpApi', scopeName: 'orders-read', isBound: true, warning: null, activeConnectionCount: 2, allowedHosts: [] },
  { targetType: 'HttpApi', scopeName: 'legacy-key', isBound: true, warning: null, activeConnectionCount: 1, allowedHosts: [] },
];

/** A fake wizard client: every method a `vi.fn` with a sensible default answer. */
export function fakeWizardClient(over: Partial<IConnectionWizardClient> = {}): IConnectionWizardClient & { [K in keyof IConnectionWizardClient]: Mock } {
  return {
    listTypes: vi.fn().mockResolvedValue(TYPE_CARDS),
    create: vi.fn().mockResolvedValue({ connectionId: CONN_ID, revisionId: REV_2, definitionId: 'aaaaaaaa-0000-0000-0000-000000000001', definitionVersionId: 'bbbbbbbb-0000-0000-0000-000000000009', revisionRowVersion: '00000000000000D2', created: true }),
    update: vi.fn().mockResolvedValue({ connectionId: CONN_ID, revisionId: REV_2, definitionId: 'aaaaaaaa-0000-0000-0000-000000000001', definitionVersionId: 'bbbbbbbb-0000-0000-0000-000000000009', revisionRowVersion: '00000000000000D3', created: false }),
    requestTest: vi.fn().mockResolvedValue(connectionTest({ revisionId: REV_2 })),
    getTest: vi.fn().mockResolvedValue(connectionTest({ revisionId: REV_2, status: 'Completed', resultCode: 'OK', httpStatus: 200, elapsedMs: 80, credentialMode: 'NotNeeded' })),
    previewImport: vi.fn().mockResolvedValue({ manifestJson: JSON.stringify({ manifestVersion: 1, operations: [{ key: 'list_orders', displayName: 'List orders', http: { method: 'GET', path: '/orders' } }] }), hint: { baseUrl: null, authType: null }, skipped: [], warnings: [] }),
    importByUrl: vi.fn().mockResolvedValue({ jobId: 'job-1', status: 'Pending', requestedAt: '2026-11-19T09:00:00Z', completedAt: null, outcomeCode: null, manifestJson: null, title: null, serverUrl: null, authType: null, warnings: [], skipped: [] }),
    getImportJob: vi.fn().mockResolvedValue({ jobId: 'job-1', status: 'Completed', requestedAt: '2026-11-19T09:00:00Z', completedAt: '2026-11-19T09:00:05Z', outcomeCode: 'OK', manifestJson: JSON.stringify({ manifestVersion: 1, operations: [{ key: 'list_orders', displayName: 'List orders', http: { method: 'GET', path: '/orders' } }, { key: 'get_order', displayName: 'Get order', http: { method: 'GET', path: '/orders/{id}' } }] }), title: 'Orders', serverUrl: null, authType: null, warnings: ['Example values were dropped.'], skipped: [] }),
    submit: vi.fn().mockResolvedValue(submissionView().submission),
    getLatestSubmission: vi.fn().mockResolvedValue(null),
    getSubmission: vi.fn().mockResolvedValue(submissionView()),
    approve: vi.fn().mockResolvedValue(undefined),
    withdraw: vi.fn().mockResolvedValue(undefined),
    getRelationalDetails: vi.fn().mockResolvedValue(SQL_DETAILS),
    putRelationalDetails: vi.fn().mockImplementation((_id: string, d: RelationalDetails) => Promise.resolve(d)),
    requestRelationalJob: vi.fn().mockResolvedValue(relationalJob({ status: 'Pending', outcomeCode: null, elapsedMs: null })),
    getRelationalJob: vi.fn().mockResolvedValue(relationalJob()),
    generateDraftTools: vi.fn().mockResolvedValue([{ toolId: 't1', toolVersionId: 'tv1', name: 'orders_list_orders', operationKey: 'list_orders' }]),
    ...over,
  } as IConnectionWizardClient & { [K in keyof IConnectionWizardClient]: Mock };
}

/** Two saved logins, as the login list returns them for any connection type (the target type follows the type asked for). */
export function savedLogins(targetType = 'Browser'): SavedLogin[] {
  return [
    { assetId: 'asset-1', name: 'Demo Portal login', projectId: null, targetType, scopeName: 'demo-portal', connectionCount: 2, kind: 'UsernamePassword', kindLabel: 'Website login', vault: { status: 'Done', result: 'Present', checkedAt: '2026-11-27T08:00:00Z' } },
    { assetId: 'asset-2', name: 'Orders login', projectId: null, targetType, scopeName: 'orders-read', connectionCount: 1, kind: 'UsernamePassword', kindLabel: 'SQL login', vault: { status: 'notChecked', result: null, checkedAt: null } },
  ];
}

const TARGET_BY_TYPE: Record<string, string> = { browser: 'Browser', 'sql-server': 'Relational', mailbox: 'Mailbox' };

/** A fake logins client: New login is available, two saved logins exist, creating returns the derived scope, the vault entry name and the fields (revision 3: no value is ever sent or returned); no login has been checked in the vault. */
export function fakeLoginsClient(over: Partial<ICredentialLoginsClient> = {}): ICredentialLoginsClient & { [K in keyof ICredentialLoginsClient]: Mock } {
  return {
    getCapabilities: vi.fn().mockResolvedValue({ canAdd: true, reason: null }),
    list: vi.fn().mockImplementation((t: string) => Promise.resolve(savedLogins(TARGET_BY_TYPE[t] ?? 'Browser'))),
    add: vi.fn().mockImplementation((i: { connectionType: string; loginName: string; connectionName: string; kind: string }) => {
      const scopeName = i.connectionName.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
      const targetType = TARGET_BY_TYPE[i.connectionType] ?? 'Browser';
      return Promise.resolve({
        assetId: 'asset-new',
        loginName: i.loginName,
        targetType,
        scopeName,
        kind: i.kind,
        vaultEntryName: `credentials/tenant-1/${targetType.toLowerCase()}/${scopeName}`,
        fields: i.kind === 'Microsoft365App' ? ['tenantId', 'clientId', 'clientSecret'] : ['username', 'password'],
      });
    }),
    getUsage: vi.fn().mockResolvedValue({ name: 'Login', kindLabel: 'Credential', scope: 'shared', lastChangedAt: null, lastChangedByName: null, connections: [] }),
    requestVaultCheck: vi.fn().mockResolvedValue({ checkId: 'check-1' }),
    getVaultCheck: vi.fn().mockResolvedValue({ status: 'notChecked', result: null, checkedAt: null, checkId: null }),
    ...over,
  } as ICredentialLoginsClient & { [K in keyof ICredentialLoginsClient]: Mock };
}

/**
 * Goes from Details through the Sign-in step with a saved login (Browser, SQL Server and Mailbox tests).
 * @param scopeName The scope name of the saved login to pick (the default fake list has demo-portal and orders-read).
 * @remarks Steps: Next from Details; wait for the saved-login list; pick the login; Save and continue.
 */
export async function signInWithSavedLogin(scopeName: string): Promise<void> {
  fireEvent.click(screen.getByRole('button', { name: 'Next' }));
  const select = await screen.findByLabelText('Saved login');
  await screen.findByRole('option', { name: /Orders login/ });
  fireEvent.change(select, { target: { value: scopeName } });
  fireEvent.click(screen.getByRole('button', { name: 'Save and continue' }));
}

/** A fake credential scopes client. */
export function fakeScopesClient(over: Partial<ICredentialScopesClient> = {}): ICredentialScopesClient & { [K in keyof ICredentialScopesClient]: Mock } {
  return {
    list: vi.fn().mockResolvedValue(SCOPES),
    ...over,
  } as ICredentialScopesClient & { [K in keyof ICredentialScopesClient]: Mock };
}

// Make `renderFramework` default to these fakes whenever this file is imported.
registerWizardFakes(fakeWizardClient, fakeScopesClient, fakeLoginsClient);
