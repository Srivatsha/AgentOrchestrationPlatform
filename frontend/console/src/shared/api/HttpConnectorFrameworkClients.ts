/**
 * File: HttpConnectorFrameworkClients.ts
 * Added 2026-11-18 (build-connector-framework). The real implementations of `IConnectorDefinitionsClient`,
 * `IConnectionsClient` and `IArtifactClient` over the Gateway routes `api/v1/connector-definitions`,
 * `api/v1/connections` and `api/v1/artifacts`, through the shared `apiFetch` (bearer token, 403 as kind `forbidden`,
 * same-origin `/api` proxy). A publish or activation sends the row version quoted as `If-Match`. Request bodies carry
 * content and ids the user chose and never a tenant, a user or an author: the server takes those from the token.
 * The artifact download is the one call that does not parse JSON: it returns the attachment as a Blob.
 */
import { getToken } from '@/features/auth/tokenStore';
import { ApiError } from './errors';
import { apiFetch } from './httpClient';
import type {
  ArtifactMetadata,
  ConnectionDetail,
  ConnectionRevisionInput,
  ConnectionRevisionRecord,
  ConnectionSummary,
  ConnectionTest,
  ConnectorImportResult,
  DefinitionDetail,
  DefinitionSummary,
  DefinitionVersionRecord,
  IArtifactClient,
  IConnectionsClient,
  IConnectorDefinitionsClient,
  ImportKind,
  ImportTargetInput,
  NewDefinitionInput,
} from './IConnectorFrameworkClient';

const DEFS = '/api/v1/connector-definitions';
const CONNS = '/api/v1/connections';

/** Encodes one path segment. */
const seg = (id: string) => encodeURIComponent(id);

/** HTTP-backed `IConnectorDefinitionsClient`. */
export class HttpConnectorDefinitionsClient implements IConnectorDefinitionsClient {
  /**
   * Lists definitions.
   * @param options `includeArchived` is sent only when true.
   * @returns The summaries.
   */
  listDefinitions(options: { includeArchived?: boolean } = {}): Promise<DefinitionSummary[]> {
    return apiFetch<DefinitionSummary[]>(`${DEFS}${options.includeArchived ? '?includeArchived=true' : ''}`);
  }

  /**
   * Reads one definition with its versions.
   * @param definitionId The definition id.
   * @returns The detail.
   */
  getDefinition(definitionId: string): Promise<DefinitionDetail> {
    return apiFetch<DefinitionDetail>(`${DEFS}/${seg(definitionId)}`);
  }

  /**
   * Reads one version with its manifest.
   * @param definitionVersionId The version id.
   * @returns The record, including the row version used as If-Match.
   */
  getVersion(definitionVersionId: string): Promise<DefinitionVersionRecord> {
    return apiFetch<DefinitionVersionRecord>(`${DEFS}/versions/${seg(definitionVersionId)}`);
  }

  /**
   * Creates a definition.
   * @param input Identity fields and an optional manifest object.
   * @returns The new ids.
   */
  createDefinition(input: NewDefinitionInput): Promise<{ definitionId: string; definitionVersionId: string }> {
    return apiFetch(DEFS, { method: 'POST', body: input });
  }

  /**
   * Saves the draft manifest.
   * @param definitionId The definition id.
   * @param manifest The manifest object.
   * @returns The draft version id.
   */
  saveDraft(definitionId: string, manifest: unknown): Promise<{ definitionVersionId: string }> {
    return apiFetch(`${DEFS}/${seg(definitionId)}/draft`, { method: 'PUT', body: { manifest } });
  }

  /**
   * Archives a definition.
   * @param definitionId The definition id.
   */
  async archiveDefinition(definitionId: string): Promise<void> {
    await apiFetch<void>(`${DEFS}/${seg(definitionId)}/archive`, { method: 'POST' });
  }

  /**
   * Publishes a draft version.
   * @param definitionVersionId The draft version id.
   * @param rowVersion The row version the reviewer saw, sent quoted as `If-Match`.
   */
  async publishVersion(definitionVersionId: string, rowVersion: string): Promise<void> {
    await apiFetch<void>(`${DEFS}/versions/${seg(definitionVersionId)}/publish`, { method: 'POST', headers: { 'If-Match': `"${rowVersion}"` } });
  }

  /**
   * Deprecates a published version.
   * @param definitionVersionId The version id.
   */
  async deprecateVersion(definitionVersionId: string): Promise<void> {
    await apiFetch<void>(`${DEFS}/versions/${seg(definitionVersionId)}/deprecate`, { method: 'POST' });
  }

  /**
   * Archives one version.
   * @param definitionVersionId The version id.
   */
  async archiveVersion(definitionVersionId: string): Promise<void> {
    await apiFetch<void>(`${DEFS}/versions/${seg(definitionVersionId)}/archive`, { method: 'POST' });
  }

  /**
   * Exports one version's manifest.
   * @param definitionVersionId The version id.
   * @returns The manifest as two-space indented JSON text.
   */
  async exportVersion(definitionVersionId: string): Promise<string> {
    const manifest = await apiFetch<unknown>(`${DEFS}/versions/${seg(definitionVersionId)}/export`);
    return JSON.stringify(manifest, null, 2);
  }

  /**
   * Imports a file as a draft.
   * @param kind openapi, postman or manifest.
   * @param content The file text (a manifest import sends the same text; the server parses it).
   * @param target Where it lands.
   * @returns The import result with the hint, skipped operations and warnings.
   */
  importFile(kind: ImportKind, content: string, target: ImportTargetInput): Promise<ConnectorImportResult> {
    return apiFetch<ConnectorImportResult>(`${DEFS}/import/${kind}`, { method: 'POST', body: { content, ...target } });
  }
}

/** HTTP-backed `IConnectionsClient`. */
export class HttpConnectionsClient implements IConnectionsClient {
  /**
   * Lists connections.
   * @param options Optional definition filter and the archived toggle.
   * @returns The summaries.
   */
  listConnections(options: { definitionId?: string | null; includeArchived?: boolean } = {}): Promise<ConnectionSummary[]> {
    const params = new URLSearchParams();
    if (options.definitionId) params.set('definitionId', options.definitionId);
    if (options.includeArchived) params.set('includeArchived', 'true');
    const qs = params.toString();
    return apiFetch<ConnectionSummary[]>(`${CONNS}${qs ? `?${qs}` : ''}`);
  }

  /**
   * Reads one connection with its revisions.
   * @param connectionId The connection id.
   * @returns The detail.
   */
  getConnection(connectionId: string): Promise<ConnectionDetail> {
    return apiFetch<ConnectionDetail>(`${CONNS}/${seg(connectionId)}`);
  }

  /**
   * Creates a connection with its first draft revision.
   * @param input Definition, name, description and the revision content.
   * @returns The new ids.
   */
  createConnection(input: { definitionId: string; name: string; description: string } & ConnectionRevisionInput): Promise<{ connectionId: string; revisionId: string }> {
    return apiFetch(CONNS, { method: 'POST', body: input });
  }

  /**
   * Renames a connection.
   * @param connectionId The connection id.
   * @param input New name and description.
   */
  async updateConnection(connectionId: string, input: { name: string; description: string }): Promise<void> {
    await apiFetch<void>(`${CONNS}/${seg(connectionId)}`, { method: 'PUT', body: input });
  }

  /**
   * Saves the draft revision.
   * @param connectionId The connection id.
   * @param input The revision content.
   * @returns The draft revision id.
   */
  saveDraft(connectionId: string, input: ConnectionRevisionInput): Promise<{ revisionId: string }> {
    return apiFetch(`${CONNS}/${seg(connectionId)}/draft`, { method: 'PUT', body: input });
  }

  /**
   * Reads one revision.
   * @param revisionId The revision id.
   * @returns The revision with its row version.
   */
  getRevision(revisionId: string): Promise<ConnectionRevisionRecord> {
    return apiFetch<ConnectionRevisionRecord>(`${CONNS}/revisions/${seg(revisionId)}`);
  }

  /**
   * Activates a draft revision.
   * @param revisionId The draft revision id.
   * @param rowVersion The row version the reviewer saw, sent quoted as `If-Match`.
   */
  async activateRevision(revisionId: string, rowVersion: string): Promise<void> {
    await apiFetch<void>(`${CONNS}/revisions/${seg(revisionId)}/activate`, { method: 'POST', headers: { 'If-Match': `"${rowVersion}"` } });
  }

  /**
   * Discards the draft revision.
   * @param connectionId The connection id.
   */
  async discardDraft(connectionId: string): Promise<void> {
    await apiFetch<void>(`${CONNS}/${seg(connectionId)}/discard-draft`, { method: 'POST' });
  }

  /**
   * Archives the connection.
   * @param connectionId The connection id.
   */
  async archiveConnection(connectionId: string): Promise<void> {
    await apiFetch<void>(`${CONNS}/${seg(connectionId)}/archive`, { method: 'POST' });
  }

  /**
   * Requests a test.
   * @param connectionId The connection id.
   * @param revisionId Optionally the revision to test; omitted means the Active one.
   * @returns The Pending test.
   */
  requestTest(connectionId: string, revisionId?: string): Promise<ConnectionTest> {
    return apiFetch<ConnectionTest>(`${CONNS}/${seg(connectionId)}/tests`, { method: 'POST', body: revisionId ? { revisionId } : {} });
  }

  /**
   * Reads a test.
   * @param connectionId The connection id.
   * @param testId The test id.
   * @returns The test's current state.
   */
  getTest(connectionId: string, testId: string): Promise<ConnectionTest> {
    return apiFetch<ConnectionTest>(`${CONNS}/${seg(connectionId)}/tests/${seg(testId)}`);
  }
}

/** HTTP-backed `IArtifactClient`. */
export class HttpArtifactClient implements IArtifactClient {
  /**
   * Reads artifact metadata.
   * @param artifactId The artifact id.
   * @returns The metadata.
   */
  getMetadata(artifactId: string): Promise<ArtifactMetadata> {
    return apiFetch<ArtifactMetadata>(`/api/v1/artifacts/${seg(artifactId)}`);
  }

  /**
   * Downloads an artifact's content.
   * @param artifactId The artifact id.
   * @returns The attachment body.
   * @remarks
   * Steps:
   * 1. GET the content route with the bearer token (not through `apiFetch`, which parses JSON).
   * 2. A network failure becomes a `network` ApiError; a non-2xx response becomes the classified ApiError (a 404 covers missing, expired and unreachable alike).
   * 3. Return the body as a Blob.
   */
  async download(artifactId: string): Promise<Blob> {
    const headers: Record<string, string> = {};
    const token = getToken();
    if (token) headers.Authorization = `Bearer ${token}`;
    let response: Response;
    try {
      response = await fetch(`/api/v1/artifacts/${seg(artifactId)}/content`, { headers });
    } catch {
      throw new ApiError('Could not reach the server. Check your connection and try again.', null, 'network');
    }
    if (!response.ok) throw await ApiError.fromResponse(response);
    return response.blob();
  }

  /**
   * Reads the retention setting.
   * @returns The retention in days.
   */
  async getRetentionDays(): Promise<number> {
    const body = await apiFetch<{ retentionDays: number }>('/api/v1/artifacts/settings');
    return body.retentionDays;
  }

  /**
   * Sets the retention setting.
   * @param days 1 to 365.
   */
  async setRetentionDays(days: number): Promise<void> {
    await apiFetch<void>('/api/v1/artifacts/settings', { method: 'PUT', body: { retentionDays: days } });
  }
}
