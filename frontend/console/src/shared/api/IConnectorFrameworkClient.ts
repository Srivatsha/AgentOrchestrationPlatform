/**
 * File: IConnectorFrameworkClient.ts
 * Added 2026-11-18 (build-connector-framework). The Agent Hub's narrow contracts for tenant connector definitions
 * (`/api/v1/connector-definitions`), connections (`/api/v1/connections`) and artifacts (`/api/v1/artifacts`). Three
 * small interfaces, one per route family (ISP), so a view injects only what it uses. The shapes mirror the Gateway's
 * camelCase JSON (ConnectorModels.cs, ArtifactContracts.cs). No type here can hold a secret: a manifest holds none, and
 * a connection revision holds a base URL, parameters and a credential target and scope NAME only. A definition has
 * no side effect field to set: only Read operations exist, so the Console never offers one.
 * Every method rejects with an `ApiError` (403 is kind `forbidden`; a maker-checker refusal is a 403 with code
 * `MAKER_CHECKER`; an invalid manifest is a 400 whose `errors` list names each path).
 */

/** Lifecycle of a definition version. */
export type DefinitionVersionStatus = 'Draft' | 'Published' | 'Deprecated' | 'Archived';

/** A definition in the list (DefinitionSummary). */
export interface DefinitionSummary {
  definitionId: string;
  key: string;
  engine: string;
  provider: string;
  displayName: string;
  description: string;
  /** A key that should come from the fixed icon list; anything else renders the default icon. */
  iconKey: string;
  createdAt: string;
  isArchived: boolean;
  latestVersionNumber: number | null;
  draftVersionId: string | null;
  latestPublishedVersionId: string | null;
  latestPublishedVersionNumber: number | null;
  /** The one connection a wizard-generated definition belongs to; null or absent for a legacy definition. The legacy screens cannot change an owned definition (409 USE_CONNECTION_WIZARD). */
  ownerConnectionId?: string | null;
}

/** A version row without its manifest (DefinitionVersionSummary). */
export interface DefinitionVersionSummary {
  definitionVersionId: string;
  versionNumber: number;
  status: DefinitionVersionStatus;
  authoredBy: string;
  authoredAt: string;
  publishedBy: string | null;
  publishedAt: string | null;
  rowVersion: string;
}

/** A definition with its versions, newest first (DefinitionDetail). */
export interface DefinitionDetail {
  definition: DefinitionSummary;
  versions: DefinitionVersionSummary[];
}

/** One version with its manifest text (DefinitionVersionRecord). */
export interface DefinitionVersionRecord {
  definitionVersionId: string;
  definitionId: string;
  key: string;
  engine: string;
  provider: string;
  versionNumber: number;
  status: DefinitionVersionStatus;
  manifestJson: string;
  manifestSha256: string | null;
  authoredBy: string;
  authoredAt: string;
  publishedBy: string | null;
  publishedAt: string | null;
  statusChangedBy: string | null;
  statusChangedAt: string | null;
  /** The token a publish must send as `If-Match`. */
  rowVersion: string;
  definitionArchived: boolean;
}

/** The identity fields of a new definition; the manifest is optional (the server makes a starter one). */
export interface NewDefinitionInput {
  key: string;
  engine: string;
  provider: string;
  displayName: string;
  description: string;
  iconKey: string;
  /** Optional manifest object; omitted means a starter manifest with one example operation. */
  manifest?: unknown;
}

/** Where an import lands: an existing definition, or a new one described here. */
export interface ImportTargetInput {
  definitionId?: string;
  key?: string;
  displayName?: string;
  description?: string;
  iconKey?: string;
}

/** Which kind of file is imported. */
export type ImportKind = 'openapi' | 'postman' | 'manifest';

/** An operation the import did not keep. */
export interface ImportSkipped {
  name: string;
  reason: string;
}

/** The result of an import (ConnectorImportResult). The auth hint never holds a value. */
export interface ConnectorImportResult {
  definitionId: string;
  definitionVersionId: string;
  rowVersion: string;
  hint: { baseUrl: string | null; authType: string | null };
  skipped: ImportSkipped[];
  warnings: string[];
}

/** Tenant connector definitions access. */
export interface IConnectorDefinitionsClient {
  /** Lists the tenant's definitions (archived ones only when `includeArchived`, which needs `connectors.manage`). */
  listDefinitions(options?: { includeArchived?: boolean }): Promise<DefinitionSummary[]>;
  /** Reads one definition with its versions. */
  getDefinition(definitionId: string): Promise<DefinitionDetail>;
  /** Reads one version with its manifest and row version. */
  getVersion(definitionVersionId: string): Promise<DefinitionVersionRecord>;
  /** Creates a definition and its first draft. */
  createDefinition(input: NewDefinitionInput): Promise<{ definitionId: string; definitionVersionId: string }>;
  /** Saves the draft manifest (a JSON object) of a definition. */
  saveDraft(definitionId: string, manifest: unknown): Promise<{ definitionVersionId: string }>;
  /** Archives a whole definition (a kill switch). */
  archiveDefinition(definitionId: string): Promise<void>;
  /** Publishes a draft with its row version as `If-Match`; the author is refused with code MAKER_CHECKER. */
  publishVersion(definitionVersionId: string, rowVersion: string): Promise<void>;
  /** Deprecates a Published version. */
  deprecateVersion(definitionVersionId: string): Promise<void>;
  /** Archives one version (a kill switch). */
  archiveVersion(definitionVersionId: string): Promise<void>;
  /** Exports one version's manifest as pretty-printed JSON text. */
  exportVersion(definitionVersionId: string): Promise<string>;
  /** Imports a file (or a manifest) as a draft; `content` is at most 2 MiB (the server answers 413 above). */
  importFile(kind: ImportKind, content: string, target: ImportTargetInput): Promise<ConnectorImportResult>;
}

/** A connection in the list (ConnectionSummary). */
export interface ConnectionSummary {
  connectionId: string;
  definitionId: string;
  definitionKey: string;
  name: string;
  description: string;
  activeRevisionId: string | null;
  createdAt: string;
  isArchived: boolean;
  rowVersion: string;
  /** build-connection-wizard: true when the definition was generated by the wizard for this connection (the Advanced tab shows it). Absent on older servers. */
  definitionOwned?: boolean;
  /** The wizard type key (rest-api, sql-server ...) of the connection's definition; absent on older servers or an unmapped definition. */
  typeKey?: string | null;
  /** The newest revision's base URL (or server), so the list needs no per-row read. */
  target?: string | null;
  /** build-browser-connection-wizard: the credential target type of the Active revision, else the Draft (null when none). Absent on older servers. */
  credentialTargetType?: string | null;
  /** The credential scope name of the Active revision, else the Draft (null when none). Absent on older servers. */
  credentialScopeName?: string | null;
  /** How many non-archived tools pin this connection (a tenant-wide count). */
  toolCount?: number;
}

/** Lifecycle of a connection revision. */
export type RevisionStatus = 'Draft' | 'Active' | 'Superseded' | 'Discarded';

/** One connection revision (ConnectionRevisionRecord). Names only for the credential. */
export interface ConnectionRevisionRecord {
  revisionId: string;
  connectionId: string;
  revisionNumber: number;
  status: RevisionStatus;
  baseUrl: string;
  parametersJson: string;
  credentialTargetType: string | null;
  credentialScopeName: string | null;
  maxRecordsPerCall: number;
  authoredBy: string;
  authoredAt: string;
  activatedBy: string | null;
  activatedAt: string | null;
  /** The token an activation must send as `If-Match`. */
  rowVersion: string;
  /** When the login this revision uses was last replaced while approved connections used it (UTC), or null. */
  loginReplacedAt?: string | null;
  /** Display name of who replaced it, or null. */
  loginReplacedByName?: string | null;
}

/** A connection with its revisions, newest first. */
export interface ConnectionDetail {
  connection: ConnectionSummary;
  revisions: ConnectionRevisionRecord[];
}

/** The content of a revision as the create and save-draft routes take it. */
export interface ConnectionRevisionInput {
  baseUrl: string;
  /** A parameters object (never secret-like values). */
  parameters: Record<string, unknown>;
  credentialTargetType: string | null;
  credentialScopeName: string | null;
  /** 1 to 1,000. */
  maxRecordsPerCall: number;
}

/** A connection test: ids, status and a generic result code only. */
export interface ConnectionTest {
  testId: string;
  connectionId: string;
  revisionId: string;
  status: 'Pending' | 'Running' | 'Completed' | 'Expired';
  requestedAt: string;
  completedAt: string | null;
  resultCode: ConnectionTestResultCode | null;
  httpStatus: number | null;
  elapsedMs: number | null;
  /** Reachability, TestRequest or SampleRequest (build-connection-wizard). */
  kind?: string;
  /** NotNeeded, Used, NoScope, HostNotAllowed, NoAllowedHosts or CredentialFailed; null until completed. */
  credentialMode?: string | null;
  /** The plain sentence for a test that ran WITHOUT its credential because the host is not allowed, or null. */
  credentialMessage?: string | null;
  /** A bounded type-skeleton preview of the response (never a value), or null. */
  previewJson?: string | null;
  /** For a sample request: the proposed operation (names and types only), or null. */
  proposalJson?: string | null;
  /** For a Browser open test: true when the final page is on the start page's site, false when the browser was sent elsewhere, null when unknown. */
  sameOrigin?: boolean | null;
}

/** The generic result codes of a test. */
export type ConnectionTestResultCode =
  | 'OK'
  | 'HOST_NOT_ALLOWED'
  | 'PRIVATE_ADDRESS'
  | 'DNS_FAILED'
  | 'CONNECT_FAILED'
  | 'TLS_FAILED'
  | 'TIMEOUT'
  | 'HTTP_STATUS'
  | 'REDIRECT_NOT_FOLLOWED'
  | 'BROWSER_NAVIGATION_FAILED'
  | 'BROWSER_BLOCKED'
  | 'BROWSER_BUSY'
  | 'BROWSER_UNAVAILABLE'
  | 'BROWSER_LOW_MEMORY';

/** Tenant connections access. */
export interface IConnectionsClient {
  /** Lists connections, optionally of one definition. */
  listConnections(options?: { definitionId?: string | null; includeArchived?: boolean }): Promise<ConnectionSummary[]>;
  /** Reads one connection with its revisions. */
  getConnection(connectionId: string): Promise<ConnectionDetail>;
  /** Creates a connection and its first Draft revision. */
  createConnection(input: { definitionId: string; name: string; description: string } & ConnectionRevisionInput): Promise<{ connectionId: string; revisionId: string }>;
  /** Renames a connection (name and description only). */
  updateConnection(connectionId: string, input: { name: string; description: string }): Promise<void>;
  /** Saves a Draft revision. */
  saveDraft(connectionId: string, input: ConnectionRevisionInput): Promise<{ revisionId: string }>;
  /** Reads one revision with its row version. */
  getRevision(revisionId: string): Promise<ConnectionRevisionRecord>;
  /** Activates a Draft revision with its row version as `If-Match`; the author is refused with code MAKER_CHECKER. */
  activateRevision(revisionId: string, rowVersion: string): Promise<void>;
  /** Discards the Draft revision. */
  discardDraft(connectionId: string): Promise<void>;
  /** Archives the connection. */
  archiveConnection(connectionId: string): Promise<void>;
  /** Requests a reachability test (202). 409 while one is open, 429 above the rate limit. */
  requestTest(connectionId: string, revisionId?: string): Promise<ConnectionTest>;
  /** Reads a test's current state. */
  getTest(connectionId: string, testId: string): Promise<ConnectionTest>;
}

/** Artifact metadata (ArtifactHttpResponse). No storage key or path. */
export interface ArtifactMetadata {
  artifactId: string;
  runId: string;
  projectId: string | null;
  recordCount: number;
  sizeBytes: number;
  createdAt: string;
  expiresAt: string;
}

/** Artifact access. */
export interface IArtifactClient {
  /** Reads one artifact's metadata. */
  getMetadata(artifactId: string): Promise<ArtifactMetadata>;
  /** Downloads one artifact's content (needs `artifacts.download`); the body is an attachment. */
  download(artifactId: string): Promise<Blob>;
  /** Reads the tenant retention in days (tenant administrators). */
  getRetentionDays(): Promise<number>;
  /** Sets the tenant retention in days, 1 to 365 (tenant administrators). */
  setRetentionDays(days: number): Promise<void>;
}
