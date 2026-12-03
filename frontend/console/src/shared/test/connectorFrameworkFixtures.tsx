/**
 * File: connectorFrameworkFixtures.tsx
 * Added 2026-11-18 (build-connector-framework). Test-only fixtures and fake clients for the connector definition,
 * connection and artifact views: sample definitions, versions, connections and revisions, one factory per narrow client
 * interface (every method a `vi.fn`, overridable) and a `renderFramework` helper that mounts a component under a router,
 * a permission set and the injected clients. Component tests mock these client INTERFACES, never the network. No secret
 * appears in any fixture: credentials are scope NAMES only.
 * Updated 2026-11-27 (build-project-connections-b): `renderFramework` also supplies a fake data client (the Data tab).
 */
import type { ReactElement } from 'react';
import { vi, type Mock } from 'vitest';
import type {
  ArtifactMetadata,
  ConnectionDetail,
  ConnectionRevisionRecord,
  ConnectionSummary,
  ConnectionTest,
  DefinitionDetail,
  DefinitionSummary,
  DefinitionVersionRecord,
  DefinitionVersionSummary,
  IArtifactClient,
  IConnectionsClient,
  IConnectorDefinitionsClient,
} from '@/shared/api/IConnectorFrameworkClient';
import type { Clients } from '@/shared/api/ClientProvider';
import { renderHub } from './agentHubFixtures';
import { fakeDataClient } from './connectionDataFixtures';
import type { IConnectionWizardClient, ICredentialScopesClient } from '@/shared/api/IConnectionWizardClient';
import type { ICredentialLoginsClient } from '@/shared/api/ICredentialLoginsClient';

/** Hooks the wizard fakes in without an import cycle (connectionWizardFixtures imports this file). */
let wizardFake: () => IConnectionWizardClient = () => ({}) as IConnectionWizardClient;
let scopesFake: () => ICredentialScopesClient = () => ({}) as ICredentialScopesClient;
let loginsFake: () => ICredentialLoginsClient = () => ({}) as ICredentialLoginsClient;

/** Registers the default wizard and scopes fakes used by `renderFramework` (called by connectionWizardFixtures). */
export function registerWizardFakes(wizard: () => IConnectionWizardClient, scopes: () => ICredentialScopesClient, logins?: () => ICredentialLoginsClient): void {
  wizardFake = wizard;
  scopesFake = scopes;
  if (logins) loginsFake = logins;
}

export const DEF_ID = 'aaaaaaaa-0000-0000-0000-000000000001';
export const DEF_V1 = 'bbbbbbbb-0000-0000-0000-000000000001';
export const DEF_V2 = 'bbbbbbbb-0000-0000-0000-000000000002';
export const CONN_ID = 'cccccccc-0000-0000-0000-000000000001';
export const REV_1 = 'dddddddd-0000-0000-0000-000000000001';
export const REV_2 = 'dddddddd-0000-0000-0000-000000000002';
export const TEST_ID = 'eeeeeeee-0000-0000-0000-000000000001';
export const ARTIFACT_ID = 'ffffffff-0000-0000-0000-000000000001';

/** A published definition with a draft in progress. */
export const DEFINITION: DefinitionSummary = {
  definitionId: DEF_ID,
  key: 'orders_api',
  engine: 'HttpApi',
  provider: 'generic',
  displayName: 'Orders API',
  description: 'Reads orders',
  iconKey: 'cloud',
  createdAt: '2026-11-10T09:00:00Z',
  isArchived: false,
  latestVersionNumber: 2,
  draftVersionId: DEF_V2,
  latestPublishedVersionId: DEF_V1,
  latestPublishedVersionNumber: 1,
};

/** The manifest of version 1 (with a connection parameter) and version 2 (one more operation). */
export const MANIFEST_V1 = {
  manifestVersion: 1,
  engine: 'HttpApi',
  provider: 'generic',
  version: '1.0.0',
  display: { name: 'Orders API', description: 'Reads orders', iconKey: 'cloud' },
  auth: { type: 'bearer' },
  connectionParameters: { type: 'object', required: ['region'], properties: { region: { type: 'string', description: 'Data region' }, pageSize: { type: 'integer' } } },
  operations: [{ key: 'list_orders', displayName: 'List orders', category: 'Orders', description: 'Lists orders', http: { method: 'GET', path: '/orders', recordsPath: '/items' } }],
};
export const MANIFEST_V2 = { ...MANIFEST_V1, operations: [...MANIFEST_V1.operations, { key: 'get_order', displayName: 'Get order', category: 'Orders', description: 'One order', http: { method: 'GET', path: '/orders/{id}', recordsPath: '' } }] };

/** Builds a version summary. */
export function versionSummary(over: Partial<DefinitionVersionSummary> = {}): DefinitionVersionSummary {
  return { definitionVersionId: DEF_V1, versionNumber: 1, status: 'Published', authoredBy: 'u1', authoredAt: '2026-11-10T09:00:00Z', publishedBy: 'u2', publishedAt: '2026-11-11T09:00:00Z', rowVersion: '00000000000000A1', ...over };
}

/** Builds a version record with its manifest. */
export function versionRecord(over: Partial<DefinitionVersionRecord> = {}): DefinitionVersionRecord {
  return {
    definitionVersionId: DEF_V1,
    definitionId: DEF_ID,
    key: 'orders_api',
    engine: 'HttpApi',
    provider: 'generic',
    versionNumber: 1,
    status: 'Published',
    manifestJson: JSON.stringify(MANIFEST_V1),
    manifestSha256: 'abc',
    authoredBy: 'u1',
    authoredAt: '2026-11-10T09:00:00Z',
    publishedBy: 'u2',
    publishedAt: '2026-11-11T09:00:00Z',
    statusChangedBy: null,
    statusChangedAt: null,
    rowVersion: '00000000000000A1',
    definitionArchived: false,
    ...over,
  };
}

/** The detail of the sample definition: v2 draft over v1 published. */
export const DEFINITION_DETAIL: DefinitionDetail = {
  definition: DEFINITION,
  versions: [versionSummary({ definitionVersionId: DEF_V2, versionNumber: 2, status: 'Draft', publishedBy: null, publishedAt: null, rowVersion: '00000000000000A2' }), versionSummary()],
};

/** A fake definitions client: every method a `vi.fn` with a sensible default answer. */
export function fakeDefinitionsClient(over: Partial<IConnectorDefinitionsClient> = {}): IConnectorDefinitionsClient & { [K in keyof IConnectorDefinitionsClient]: Mock } {
  return {
    listDefinitions: vi.fn().mockResolvedValue([DEFINITION]),
    getDefinition: vi.fn().mockResolvedValue(DEFINITION_DETAIL),
    getVersion: vi.fn().mockImplementation(async (id: string) =>
      id === DEF_V2 ? versionRecord({ definitionVersionId: DEF_V2, versionNumber: 2, status: 'Draft', manifestJson: JSON.stringify(MANIFEST_V2), rowVersion: '00000000000000A2', publishedBy: null, publishedAt: null }) : versionRecord(),
    ),
    createDefinition: vi.fn().mockResolvedValue({ definitionId: DEF_ID, definitionVersionId: DEF_V2 }),
    saveDraft: vi.fn().mockResolvedValue({ definitionVersionId: DEF_V2 }),
    archiveDefinition: vi.fn().mockResolvedValue(undefined),
    publishVersion: vi.fn().mockResolvedValue(undefined),
    deprecateVersion: vi.fn().mockResolvedValue(undefined),
    archiveVersion: vi.fn().mockResolvedValue(undefined),
    exportVersion: vi.fn().mockResolvedValue('{\n  "manifestVersion": 1\n}'),
    importFile: vi.fn().mockResolvedValue({
      definitionId: DEF_ID,
      definitionVersionId: DEF_V2,
      rowVersion: '00000000000000A2',
      hint: { baseUrl: 'https://api.example.com/v1', authType: 'bearer' },
      skipped: [{ name: 'POST /orders', reason: 'Only GET and HEAD operations are imported.' }],
      warnings: ['Example values were dropped.'],
    }),
    ...over,
  } as IConnectorDefinitionsClient & { [K in keyof IConnectorDefinitionsClient]: Mock };
}

/** An Active connection with a Draft revision in progress. */
export const CONNECTION: ConnectionSummary = {
  connectionId: CONN_ID,
  definitionId: DEF_ID,
  definitionKey: 'orders_api',
  name: 'Orders production',
  description: 'The live orders service',
  activeRevisionId: REV_1,
  createdAt: '2026-11-12T09:00:00Z',
  isArchived: false,
  rowVersion: '00000000000000C1',
  typeKey: 'rest-api',
  target: 'https://api.example.com/v1',
  toolCount: 3,
};

/** Builds a revision. The credential fields hold names only. */
export function revision(over: Partial<ConnectionRevisionRecord> = {}): ConnectionRevisionRecord {
  return {
    revisionId: REV_1,
    connectionId: CONN_ID,
    revisionNumber: 1,
    status: 'Active',
    baseUrl: 'https://api.example.com/v1',
    parametersJson: '{"region":"eu"}',
    credentialTargetType: 'HttpApi',
    credentialScopeName: 'orders-read',
    maxRecordsPerCall: 500,
    authoredBy: 'u1',
    authoredAt: '2026-11-12T09:00:00Z',
    activatedBy: 'u2',
    activatedAt: '2026-11-13T09:00:00Z',
    rowVersion: '00000000000000D1',
    ...over,
  };
}

/** The connection with revision 1 Active and revision 2 a Draft. */
export const CONNECTION_DETAIL: ConnectionDetail = {
  connection: CONNECTION,
  revisions: [revision({ revisionId: REV_2, revisionNumber: 2, status: 'Draft', activatedBy: null, activatedAt: null, rowVersion: '00000000000000D2', maxRecordsPerCall: 200 }), revision()],
};

/** Builds a connection test. */
export function connectionTest(over: Partial<ConnectionTest> = {}): ConnectionTest {
  return { testId: TEST_ID, connectionId: CONN_ID, revisionId: REV_1, status: 'Pending', requestedAt: '2026-11-18T09:00:00Z', completedAt: null, resultCode: null, httpStatus: null, elapsedMs: null, ...over };
}

/** A fake connections client: every method a `vi.fn` with a sensible default answer. */
export function fakeConnectionsClient(over: Partial<IConnectionsClient> = {}): IConnectionsClient & { [K in keyof IConnectionsClient]: Mock } {
  return {
    listConnections: vi.fn().mockResolvedValue([CONNECTION]),
    getConnection: vi.fn().mockResolvedValue(CONNECTION_DETAIL),
    createConnection: vi.fn().mockResolvedValue({ connectionId: CONN_ID, revisionId: REV_1 }),
    updateConnection: vi.fn().mockResolvedValue(undefined),
    saveDraft: vi.fn().mockResolvedValue({ revisionId: REV_2 }),
    getRevision: vi.fn().mockResolvedValue(revision()),
    activateRevision: vi.fn().mockResolvedValue(undefined),
    discardDraft: vi.fn().mockResolvedValue(undefined),
    archiveConnection: vi.fn().mockResolvedValue(undefined),
    requestTest: vi.fn().mockResolvedValue(connectionTest()),
    getTest: vi.fn().mockResolvedValue(connectionTest({ status: 'Completed', resultCode: 'OK', httpStatus: 200, elapsedMs: 120 })),
    ...over,
  } as IConnectionsClient & { [K in keyof IConnectionsClient]: Mock };
}

/** Sample artifact metadata. */
export const ARTIFACT: ArtifactMetadata = { artifactId: ARTIFACT_ID, runId: 'r1', projectId: null, recordCount: 900, sizeBytes: 4096, createdAt: '2026-11-18T09:00:00Z', expiresAt: '2026-12-18T09:00:00Z' };

/** A fake artifact client. */
export function fakeArtifactClient(over: Partial<IArtifactClient> = {}): IArtifactClient & { [K in keyof IArtifactClient]: Mock } {
  return {
    getMetadata: vi.fn().mockResolvedValue(ARTIFACT),
    download: vi.fn().mockResolvedValue(new Blob(['{"rows":[]}'], { type: 'application/json' })),
    getRetentionDays: vi.fn().mockResolvedValue(30),
    setRetentionDays: vi.fn().mockResolvedValue(undefined),
    ...over,
  } as IConnectorArtifactMock;
}

/** The artifact fake's type. */
type IConnectorArtifactMock = IArtifactClient & { [K in keyof IArtifactClient]: Mock };

/**
 * Mounts a component with the connector framework clients faked.
 * @param ui The element to render.
 * @param options Permission codes, initial URL and client overrides (the three framework clients default to fakes).
 * @returns The render result.
 */
export function renderFramework(ui: ReactElement, options: { codes?: readonly string[]; url?: string; clients?: Partial<Clients>; userId?: string } = {}) {
  return renderHub(ui, {
    codes: options.codes,
    url: options.url,
    userId: options.userId,
    clients: { connectorDefinitionsClient: fakeDefinitionsClient(), connectionsClient: fakeConnectionsClient(), artifactClient: fakeArtifactClient(), connectionWizardClient: wizardFake(), connectionDataClient: fakeDataClient(), credentialScopesClient: scopesFake(), credentialLoginsClient: loginsFake(), ...options.clients },
  });
}
