/**
 * File: capabilityFixtures.tsx
 * Added 2026-12-02 (build-capabilities-17d). Test-only fixtures for the capability screens: a capability list as the server would send it
 * (a browser-like, a SQL-like and a no-connection capability, a capability that is not available, and an INVENTED capability with invented
 * action names, to prove the screens draw whatever the server lists), connections with definitions of two engines, a fake capability client,
 * and a mounting helper for the Agent Hub screens. Every client member is a `vi.fn`. Component tests fake these INTERFACES, never the network.
 * Names here are test data only; the components under test hold none of them.
 */
import { vi, type Mock } from 'vitest';
import type { AgentCapability, CapabilityType, ICapabilityTypesClient } from '@/shared/api/ICapabilityTypesClient';
import type { ConnectionSummary, DefinitionSummary, IConnectionsClient, IConnectorDefinitionsClient } from '@/shared/api/IConnectorFrameworkClient';
import type { Clients } from '@/shared/api/ClientProvider';
import { fakeOperationsClient, NO_PROJECTS, fakeNodeTypeClient } from './agentHubFixtures';

export const CONN_BROWSER = 'b1111111-0000-0000-0000-000000000001';
export const CONN_BROWSER_2 = 'b1111111-0000-0000-0000-000000000002';
export const CONN_SQL = 'c1111111-0000-0000-0000-000000000001';
export const CONN_ARCHIVED = 'b1111111-0000-0000-0000-000000000009';
const DEF_BROWSER = 'd1111111-0000-0000-0000-000000000001';
const DEF_SQL = 'd1111111-0000-0000-0000-000000000002';

/** A capability list as the server sends it. */
export function capabilityTypes(): CapabilityType[] {
  return [
    {
      key: 'webby',
      name: 'Browser',
      description: 'Use a website through a managed browser.',
      engine: 'Browser',
      requiresConnection: true,
      supportsSecureText: true,
      isAvailable: true,
      operations: [
        { key: 'navigate', name: 'Open and navigate', sideEffect: 'Read', description: 'Go to a page.', isEnabled: true },
        { key: 'read_text', name: 'Read page text', sideEffect: 'Read', description: 'Read the text of a page.', isEnabled: true },
        { key: 'click', name: 'Click', sideEffect: 'Write', description: 'Click something.', isEnabled: true },
        { key: 'type_into', name: 'Type', sideEffect: 'Write', description: 'Type into a field.', isEnabled: true },
        { key: 'upload_file', name: 'Upload a file', sideEffect: 'Write', description: 'Upload.', isEnabled: false },
      ],
    },
    {
      key: 'datastore',
      name: 'SQL',
      description: 'Read a database through approved queries.',
      engine: 'Relational',
      requiresConnection: true,
      supportsSecureText: false,
      isAvailable: true,
      operations: [
        { key: 'describe', name: 'Describe', sideEffect: 'Read', description: 'List tables.', isEnabled: true },
        { key: 'read_table', name: 'Read table', sideEffect: 'Read', description: 'Read rows.', isEnabled: true },
      ],
    },
    {
      key: 'maths',
      name: 'Calculate',
      description: 'Work out an expression.',
      engine: null,
      requiresConnection: false,
      supportsSecureText: false,
      isAvailable: true,
      operations: [{ key: 'evaluate', name: 'Expressions', sideEffect: 'Read', description: 'Evaluate.', isEnabled: true }],
    },
    {
      key: 'green_screen',
      name: 'Mainframe',
      description: 'Use a green screen.',
      engine: 'Terminal',
      requiresConnection: true,
      supportsSecureText: false,
      isAvailable: false,
      operations: [{ key: 'send_keys', name: 'Send keys', sideEffect: 'Write', description: 'Keys.', isEnabled: true }],
    },
  ];
}

/** An invented capability (invented engine and actions) that no component knows about. */
export function inventedCapability(): CapabilityType {
  return {
    key: 'zeta',
    name: 'Zeta machine',
    description: 'A made-up capability.',
    engine: 'ZetaEngine',
    requiresConnection: true,
    supportsSecureText: false,
    isAvailable: true,
    operations: [
      { key: 'frobnicate', name: 'Frobnicate', sideEffect: 'Read', description: 'Frob.', isEnabled: true },
      { key: 'defrobnicate', name: 'Defrobnicate', sideEffect: 'Write', description: 'Defrob.', isEnabled: true },
    ],
  };
}

/** A declaration, overridable. */
export function declared(over: Partial<AgentCapability> = {}): AgentCapability {
  return { capabilityKey: 'webby', connectionId: CONN_BROWSER, allowedOperations: ['navigate', 'read_text'], secureTextAssetName: null, ...over };
}

/** One connection row, overridable. */
function connection(connectionId: string, definitionId: string, name: string, over: Partial<ConnectionSummary> = {}): ConnectionSummary {
  return { connectionId, definitionId, definitionKey: 'k', name, description: '', activeRevisionId: 'r1', createdAt: '2026-11-01T00:00:00Z', isArchived: false, rowVersion: '1', credentialTargetType: 'Website', credentialScopeName: 'portal', ...over };
}

/** The connections the tests offer: two of the browser engine, one SQL, one archived browser. */
export function connectionSummaries(): ConnectionSummary[] {
  return [
    connection(CONN_BROWSER, DEF_BROWSER, 'Vendor Portal'),
    connection(CONN_BROWSER_2, DEF_BROWSER, 'Partner Portal', { credentialScopeName: 'other' }),
    connection(CONN_SQL, DEF_SQL, 'DemoLab ERP', { credentialTargetType: 'SqlServer', credentialScopeName: 'erp' }),
    connection(CONN_ARCHIVED, DEF_BROWSER, 'Old Portal', { isArchived: true }),
  ];
}

/** The definitions behind those connections, giving each its engine. */
export function definitionSummaries(): DefinitionSummary[] {
  const base = { provider: 'p', description: '', iconKey: '', createdAt: '2026-11-01T00:00:00Z', isArchived: false, latestVersionNumber: 1, draftVersionId: null, latestPublishedVersionId: 'v', latestPublishedVersionNumber: 1 };
  return [
    { ...base, definitionId: DEF_BROWSER, key: 'browser', engine: 'Browser', displayName: 'Browser' },
    { ...base, definitionId: DEF_SQL, key: 'sql', engine: 'Relational', displayName: 'SQL Server' },
  ];
}

/** A fake capability client answering the given list. */
export function fakeCapabilityClient(types: CapabilityType[] = capabilityTypes()): ICapabilityTypesClient & { listTypes: Mock } {
  return { listTypes: vi.fn().mockResolvedValue(types) } as ICapabilityTypesClient & { listTypes: Mock };
}

/** The extra clients the capability screens read: capability list, connections and definitions (both fakes). */
export function capabilityClients(over: Partial<Clients> = {}): Partial<Clients> {
  return {
    projectClient: NO_PROJECTS,
    connectorOperationsClient: fakeOperationsClient(),
    nodeTypeReferenceClient: fakeNodeTypeClient(),
    capabilityTypesClient: fakeCapabilityClient(),
    connectionsClient: { listConnections: vi.fn().mockResolvedValue(connectionSummaries()) } as unknown as IConnectionsClient,
    connectorDefinitionsClient: { listDefinitions: vi.fn().mockResolvedValue(definitionSummaries()) } as unknown as IConnectorDefinitionsClient,
    ...over,
  };
}
