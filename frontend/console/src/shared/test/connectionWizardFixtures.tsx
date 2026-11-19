/**
 * File: connectionWizardFixtures.tsx
 * Added 2026-11-19 (build-connection-wizard). Test-only fixtures and fake clients for the connection wizard, the approval
 * panel, the connection tabs and the allowed hosts screen: type cards (REST available, a SQL Server card that plugs in
 * through the same schema, and coming-soon cards), a submission view, credential scopes, and one factory per client
 * interface (every method a `vi.fn`, overridable). Component tests fake these INTERFACES, never the network. No secret
 * appears in any fixture: credentials are scope NAMES only.
 */
import { vi, type Mock } from 'vitest';
import type {
  ConnectionTypeCard,
  CredentialScope,
  IConnectionWizardClient,
  ICredentialScopesClient,
  SubmissionView,
} from '@/shared/api/IConnectionWizardClient';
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

/** A SQL Server card that plugs in through the same contract (a field the wizard has no code for). */
export const SQL_CARD: ConnectionTypeCard = {
  typeKey: 'sql-server',
  displayName: 'SQL Server',
  group: 'Databases',
  iconKey: 'sql-server',
  status: 'available',
  engine: 'Relational',
  provider: 'sqlserver',
  formSchema: {
    fields: [
      { name: 'name', label: 'Name', type: 'text', required: true, defaultValue: null, options: null, helpText: null },
      { name: 'baseUrl', label: 'Server', type: 'text', required: true, defaultValue: null, options: null, helpText: null },
      { name: 'database', label: 'Database', type: 'text', required: true, defaultValue: null, options: null, helpText: null },
      { name: 'encryption', label: 'Encryption mode', type: 'select', required: true, defaultValue: 'Required', options: ['Required', 'Optional'], helpText: null },
    ],
    jsonSchema: '{}',
  },
  test: { kind: 'reachability', description: 'The Runner connects and runs a trivial check.' },
  discover: [{ key: 'tables', label: 'Tables and views', description: 'List what can be read.' }],
};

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
    credential: { scope: 'orders-read', host: 'api2.example.com:443', hostStatus: 'listed', text: 'Credential orders-read will be sent to api2.example.com:443: on the allowed list.' },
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

/** Two credential scopes: one with an Active and a Pending host, one with no allowed hosts set. */
export const SCOPES: CredentialScope[] = [
  {
    targetType: 'HttpApi',
    scopeName: 'orders-read',
    isBound: true,
    warning: null,
    activeConnectionCount: 2,
    allowedHosts: [
      { entryId: ENTRY_ID, host: 'api.example.com', port: 443, isWildcard: false, status: 'Active', addedBy: 'u1', addedAt: '2026-11-10T09:00:00Z', approvedBy: 'u2', approvedAt: '2026-11-10T10:00:00Z', rowVersion: '00000000000000E1' },
      { entryId: '88888888-0000-0000-0000-000000000002', host: '*.example.com', port: 443, isWildcard: true, status: 'Pending', addedBy: 'u1', addedAt: '2026-11-11T09:00:00Z', approvedBy: null, approvedAt: null, rowVersion: '00000000000000E2' },
    ],
  },
  { targetType: 'HttpApi', scopeName: 'legacy-key', isBound: false, warning: 'No allowed hosts are set for credential legacy-key. Active connections still receive it on any permitted host; Draft tests run without it. Ask an Admin to set allowed hosts.', activeConnectionCount: 1, allowedHosts: [] },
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
    generateDraftTools: vi.fn().mockResolvedValue([{ toolId: 't1', toolVersionId: 'tv1', name: 'orders_list_orders', operationKey: 'list_orders' }]),
    ...over,
  } as IConnectionWizardClient & { [K in keyof IConnectionWizardClient]: Mock };
}

/** A fake credential scopes client. */
export function fakeScopesClient(over: Partial<ICredentialScopesClient> = {}): ICredentialScopesClient & { [K in keyof ICredentialScopesClient]: Mock } {
  return {
    list: vi.fn().mockResolvedValue(SCOPES),
    addHost: vi.fn().mockResolvedValue(SCOPES[0].allowedHosts[0]),
    approveHost: vi.fn().mockResolvedValue(SCOPES[0].allowedHosts[0]),
    removeHost: vi.fn().mockResolvedValue(undefined),
    ...over,
  } as ICredentialScopesClient & { [K in keyof ICredentialScopesClient]: Mock };
}

// Make `renderFramework` default to these fakes whenever this file is imported.
registerWizardFakes(fakeWizardClient, fakeScopesClient);
