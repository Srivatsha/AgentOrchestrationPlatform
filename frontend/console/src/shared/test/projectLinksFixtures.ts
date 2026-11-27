/**
 * File: projectLinksFixtures.ts
 * Added 2026-11-26 (build-project-connections A8). Test-only fixtures and a fake `IProjectLinksClient` for the project link screens:
 * link rows in each status, the Link screen's choices (a SQL Server connection with operations, a mailbox without), an approval view
 * with "also reaches" lines, the pending queue and a login usage. Every client method is a `vi.fn`, overridable. Component tests fake
 * these INTERFACES, never the network. No fixture holds a user name, password or vault path.
 */
import { vi, type Mock } from 'vitest';
import type { ICredentialLoginsClient, LoginUsage } from '@/shared/api/ICredentialLoginsClient';
import type {
  IProjectLinksClient,
  LinkChoices,
  LinkRevisionView,
  PendingLink,
  ProjectLinkRow,
  ProjectSideLinkRow,
} from '@/shared/api/IProjectLinksClient';

export const LINK_PROJECT_AP = { id: 'a1111111-0000-0000-0000-000000000001', name: 'Accounts Payable' };
export const LINK_PROJECT_VO = { id: 'a1111111-0000-0000-0000-000000000002', name: 'Vendor Onboarding' };
export const LINK_PROJECT_ME = { id: 'a1111111-0000-0000-0000-000000000003', name: 'Month-end Close' };
export const LINK_CONN = { id: 'c1111111-0000-0000-0000-000000000001', name: 'ERP database', typeKey: 'sql-server' };
export const LINK_ASSET_AP = 'd1111111-0000-0000-0000-000000000001';
export const LINK_ASSET_SHARED = 'd1111111-0000-0000-0000-000000000002';
export const LINK_REV_PENDING = 'e1111111-0000-0000-0000-000000000001';

/** An approved link row, overridable. */
export function linkRow(over: Partial<ProjectLinkRow> = {}): ProjectLinkRow {
  return {
    linkId: 'f1111111-0000-0000-0000-000000000001',
    project: LINK_PROJECT_AP,
    origin: 'Requested',
    status: 'Approved',
    login: { assetId: LINK_ASSET_AP, name: 'AP service account', scope: 'project', kindLabel: 'SQL login' },
    dataScope: 'all',
    operationCount: 0,
    operations: [],
    approvedRevisionId: 'e1111111-0000-0000-0000-0000000000a1',
    pendingRevisionId: null,
    canChange: true,
    canWithdraw: false,
    canRemove: true,
    ...over,
  };
}

/** The three rows of the mockup: two approved, one waiting. */
export function mockupRows(): ProjectLinkRow[] {
  return [
    linkRow(),
    linkRow({ linkId: 'f1111111-0000-0000-0000-000000000002', project: LINK_PROJECT_VO, login: { assetId: 'x', name: 'Onboarding reader', scope: 'project', kindLabel: 'SQL login' } }),
    linkRow({
      linkId: 'f1111111-0000-0000-0000-000000000003',
      project: LINK_PROJECT_ME,
      status: 'WaitingForApproval',
      login: { assetId: LINK_ASSET_SHARED, name: 'Finance shared reader', scope: 'shared', kindLabel: 'SQL login' },
      pendingRevisionId: LINK_REV_PENDING,
      canChange: false,
      canWithdraw: true,
    }),
  ];
}

/** A project-side row for a connection. */
export function projectSideRow(over: Partial<ProjectSideLinkRow> = {}): ProjectSideLinkRow {
  return { ...linkRow(), connection: LINK_CONN, usedBy: { workflows: 2, intakes: 0 }, ...over };
}

/** The Link screen's choices for the SQL Server connection: two logins, three operations, adding allowed. */
export function sqlChoices(over: Partial<LinkChoices> = {}): LinkChoices {
  return {
    logins: [
      { assetId: LINK_ASSET_SHARED, name: 'Finance shared reader', scope: 'shared', kindLabel: 'SQL login', isConnectionLogin: true },
      { assetId: LINK_ASSET_AP, name: 'AP service account', scope: 'project', kindLabel: 'SQL login', isConnectionLogin: false },
    ],
    operations: [
      { key: 'read.invoices', displayName: 'Read invoices', kind: 'Table' },
      { key: 'read.vendors', displayName: 'Read vendors', kind: 'Table' },
      { key: 'read.open_pos', displayName: 'Read open purchase orders', kind: 'View' },
    ],
    needsLogin: true,
    canAddLogin: true,
    addLoginReason: null,
    connectionName: 'ERP database',
    connectionTypeKey: 'sql-server',
    offeredKindLabel: 'SQL login',
    offeredKind: 'UsernamePassword',
    destination: 'erp-sql.corp.local, database ErpMain',
    ...over,
  };
}

/** The choices for a mailbox connection: a login, no operations. */
export function mailboxChoices(): LinkChoices {
  return sqlChoices({ operations: [], connectionName: 'AP inbox', connectionTypeKey: 'mailbox', offeredKindLabel: 'Mailbox login', destination: 'ap@corp.example (IMAP)' });
}

/** An approval view of a new link, requested by someone else, with one "also reaches" line. */
export function revisionView(over: Partial<LinkRevisionView> = {}): LinkRevisionView {
  return {
    linkId: 'f1111111-0000-0000-0000-000000000003',
    revisionId: LINK_REV_PENDING,
    status: 'Pending',
    changeKind: 'Create',
    project: LINK_PROJECT_ME,
    connection: LINK_CONN,
    destination: 'erp-sql.corp.local, database ErpMain',
    login: { assetId: LINK_ASSET_SHARED, name: 'Finance shared reader', scope: 'shared', kindLabel: 'SQL login' },
    loginOrigin: 'Shared login',
    previousLogin: null,
    dataScope: { mode: 'all', operations: [], totalOperations: 6 },
    previousDataScope: null,
    alsoReaches: [{ connectionName: 'Finance reporting database', projectName: 'Month-end Close', via: 'link' }],
    requestedBy: { displayName: 'Sam K.' },
    requestedAt: '2026-11-26T14:12:00Z',
    canApprove: true,
    cannotApproveReason: null,
    loginCheck: { verdict: 'readOnly', checkedAt: '2026-11-27T09:00:00Z', jobOpen: false, canCheck: true, cannotCheckCode: null },
    approvalBlocked: false,
    approvalBlockedCode: null,
    approvalBlockedMessage: null,
    ...over,
  };
}

/** One pending queue entry. */
export function pendingLink(over: Partial<PendingLink> = {}): PendingLink {
  return {
    linkId: 'f1111111-0000-0000-0000-000000000003',
    revisionId: LINK_REV_PENDING,
    changeKind: 'Create',
    project: LINK_PROJECT_ME,
    connection: LINK_CONN,
    login: { assetId: LINK_ASSET_SHARED, name: 'Finance shared reader', scope: 'shared', kindLabel: 'SQL login' },
    requestedBy: { displayName: 'Sam K.' },
    requestedAt: '2026-11-26T14:12:00Z',
    isOwnRequest: false,
    ...over,
  };
}

/** A login usage with an approved connection, a waiting one and a link. */
export function loginUsage(over: Partial<LoginUsage> = {}): LoginUsage {
  return {
    name: 'AP service account',
    kindLabel: 'SQL login',
    scope: 'project',
    lastChangedAt: '2026-11-12T10:00:00Z',
    lastChangedByName: 'Priya N.',
    connections: [
      { connectionId: 'c1', connectionName: 'ERP database', typeKey: 'sql-server', projectName: 'Accounts Payable', status: 'Approved', via: 'link' },
      { connectionId: 'c2', connectionName: 'AP inbox', typeKey: 'mailbox', projectName: null, status: 'Approved', via: 'connection' },
      { connectionId: 'c3', connectionName: 'File server', typeKey: 'rest-api', projectName: 'Vendor Onboarding', status: 'WaitingForApproval', via: 'link' },
    ],
    ...over,
  };
}

/** A fake link client; every method is a `vi.fn` the test may override. */
export function fakeLinksClient(over: Partial<IProjectLinksClient> = {}): { [K in keyof IProjectLinksClient]: Mock } {
  const base: IProjectLinksClient = {
    listForConnection: vi.fn(async () => mockupRows()),
    listForProject: vi.fn(async () => [projectSideRow()]),
    listLinkable: vi.fn(async () => []),
    getChoices: vi.fn(async () => sqlChoices()),
    request: vi.fn(async () => ({ linkId: 'new', revisionId: 'rev', status: 'WaitingForApproval' })),
    change: vi.fn(async () => ({ linkId: 'new', revisionId: 'rev', status: 'WaitingForApproval' })),
    getRevision: vi.fn(async () => revisionView()),
    requestLoginCheck: vi.fn(async () => ({ jobId: 'job-1' })),
    getLoginCheck: vi.fn(async () => ({ status: 'Completed' as const, outcomeCode: null, message: null, checkedAt: '2026-11-27T10:00:00Z', verdict: 'readOnly' as const })),
    listPending: vi.fn(async () => [pendingLink()]),
    approve: vi.fn(async () => undefined),
    reject: vi.fn(async () => undefined),
    withdraw: vi.fn(async () => undefined),
    remove: vi.fn(async () => undefined),
  };
  return { ...base, ...over } as { [K in keyof IProjectLinksClient]: Mock };
}

/** A fake logins client for the Link flow and the Credential asset view; every method is a `vi.fn`. */
export function fakeLoginsForLinks(over: Partial<ICredentialLoginsClient> = {}): { [K in keyof ICredentialLoginsClient]: Mock } {
  const base: ICredentialLoginsClient = {
    getCapabilities: vi.fn(async () => ({ canAdd: true, reason: null })),
    list: vi.fn(async () => []),
    add: vi.fn(async () => ({
      assetId: 'd1111111-0000-0000-0000-000000000009',
      loginName: 'Close team reader',
      targetType: 'Relational',
      scopeName: 'close-team-reader',
      kind: 'UsernamePassword',
      vaultEntryName: 'credentials/tenant-1/relational/close-team-reader',
      fields: ['username', 'password'],
    })),
    getUsage: vi.fn(async () => loginUsage()),
    requestVaultCheck: vi.fn(async () => ({ checkId: 'check-1' })),
    getVaultCheck: vi.fn(async () => ({ status: 'notChecked' as const, result: null, checkedAt: null, checkId: null })),
  };
  return { ...base, ...over } as { [K in keyof ICredentialLoginsClient]: Mock };
}
