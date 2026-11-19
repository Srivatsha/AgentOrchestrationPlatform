/**
 * File: HttpConnectionWizardClients.ts
 * Added 2026-11-19 (build-connection-wizard). The real implementations of `IConnectionWizardClient` and
 * `ICredentialScopesClient` over the Gateway routes `api/v1/connection-types`, `api/v1/connections/...` (wizard save,
 * tests, submissions, draft tools), `api/v1/connector-definitions/import/url` and `api/v1/credential-scopes`, through
 * the shared `apiFetch` (bearer token, 403 as kind `forbidden`, same-origin `/api` proxy). An approval, an allowed-host
 * approval and a removal send the row version quoted as `If-Match`. Bodies carry content and ids the user chose and
 * never a tenant, user or author: the server takes those from the token.
 */
import { ApiError } from './errors';
import { apiFetch } from './httpClient';
import type {
  AllowedHostEntry,
  ConnectionTypeCard,
  CredentialScope,
  DraftToolResult,
  ImportPreview,
  RelationalDetails,
  RelationalJob,
  IConnectionWizardClient,
  ICredentialScopesClient,
  SpecImportJob,
  SubmissionRecord,
  SubmissionView,
  WizardSaveInput,
  WizardSaveResult,
  WizardTest,
  WizardTestRequest,
} from './IConnectionWizardClient';

const CONNS = '/api/v1/connections';
const SCOPES = '/api/v1/credential-scopes';

/** Encodes one path segment. */
const seg = (id: string) => encodeURIComponent(id);

/** HTTP-backed `IConnectionWizardClient`. */
export class HttpConnectionWizardClient implements IConnectionWizardClient {
  /**
   * Lists the type cards.
   * @returns The ordered cards.
   */
  listTypes(): Promise<ConnectionTypeCard[]> {
    return apiFetch<ConnectionTypeCard[]>('/api/v1/connection-types');
  }

  /**
   * Creates a connection through the wizard.
   * @param input The facts and the Discover choices.
   * @returns The ids.
   */
  create(input: WizardSaveInput): Promise<WizardSaveResult> {
    return apiFetch<WizardSaveResult>(`${CONNS}/wizard`, { method: 'POST', body: input });
  }

  /**
   * Saves the wizard's connection again.
   * @param connectionId The connection.
   * @param input The facts and the Discover choices.
   * @returns The ids.
   */
  update(connectionId: string, input: WizardSaveInput): Promise<WizardSaveResult> {
    return apiFetch<WizardSaveResult>(`${CONNS}/${seg(connectionId)}/wizard`, { method: 'PUT', body: input });
  }

  /**
   * Requests a test of the Draft revision.
   * @param connectionId The connection.
   * @param body The kind and its arguments.
   * @returns The Pending test.
   */
  requestTest(connectionId: string, body: WizardTestRequest): Promise<WizardTest> {
    return apiFetch<WizardTest>(`${CONNS}/${seg(connectionId)}/tests`, { method: 'POST', body });
  }

  /**
   * Reads a test.
   * @param connectionId The connection.
   * @param testId The test.
   * @returns Its current state, with the credential mode, preview and proposal when finished.
   */
  getTest(connectionId: string, testId: string): Promise<WizardTest> {
    return apiFetch<WizardTest>(`${CONNS}/${seg(connectionId)}/tests/${seg(testId)}`);
  }

  /**
   * Previews a file import: the server parses it and returns the proposal, storing nothing.
   * @param format openapi, postman or manifest.
   * @param content The file text (at most 2 MiB).
   * @returns The manifest, the connection hint, the skipped operations and the warnings.
   */
  previewImport(format: 'openapi' | 'postman' | 'manifest', content: string): Promise<ImportPreview> {
    return apiFetch<ImportPreview>('/api/v1/connector-definitions/import/preview', { method: 'POST', body: { format, content } });
  }

  /**
   * Queues an import of a spec by URL.
   * @param input The format, the https link and optionally the connection.
   * @returns The Pending job.
   */
  importByUrl(input: { format: 'openapi' | 'postman'; url: string; connectionId?: string }): Promise<SpecImportJob> {
    return apiFetch<SpecImportJob>('/api/v1/connector-definitions/import/url', { method: 'POST', body: input });
  }

  /**
   * Reads an import job.
   * @param jobId The job.
   * @returns Its state and, once Completed, the proposed manifest.
   */
  getImportJob(jobId: string): Promise<SpecImportJob> {
    return apiFetch<SpecImportJob>(`/api/v1/connector-definitions/import/url/${seg(jobId)}`);
  }

  /**
   * Submits the Draft for approval.
   * @param connectionId The connection.
   * @returns The Pending submission.
   */
  submit(connectionId: string): Promise<SubmissionRecord> {
    return apiFetch<SubmissionRecord>(`${CONNS}/${seg(connectionId)}/submit`, { method: 'POST' });
  }

  /**
   * Reads the newest submission's review view.
   * @param connectionId The connection.
   * @returns The view, or null when the connection never had a submission (404).
   */
  async getLatestSubmission(connectionId: string): Promise<SubmissionView | null> {
    try {
      return await apiFetch<SubmissionView>(`${CONNS}/${seg(connectionId)}/submission`);
    } catch (e) {
      if (e instanceof ApiError && e.status === 404) return null;
      throw e;
    }
  }

  /**
   * Reads one submission's review view.
   * @param submissionId The submission.
   * @returns The view.
   */
  getSubmission(submissionId: string): Promise<SubmissionView> {
    return apiFetch<SubmissionView>(`${CONNS}/submissions/${seg(submissionId)}`);
  }

  /**
   * Approves a submission.
   * @param submissionId The submission.
   * @param echo The view's row version (sent quoted as `If-Match`) and the two hashes the approver was shown.
   */
  async approve(submissionId: string, echo: { rowVersion: string; manifestSha256: string; revisionSha256: string }): Promise<void> {
    await apiFetch<void>(`${CONNS}/submissions/${seg(submissionId)}/approve`, {
      method: 'POST',
      headers: { 'If-Match': `"${echo.rowVersion}"` },
      body: { manifestSha256: echo.manifestSha256, revisionSha256: echo.revisionSha256 },
    });
  }

  /**
   * Withdraws a Pending submission.
   * @param submissionId The submission.
   */
  async withdraw(submissionId: string): Promise<void> {
    await apiFetch<void>(`${CONNS}/submissions/${seg(submissionId)}/withdraw`, { method: 'POST' });
  }

  /**
   * Reads the SQL Server details of a revision.
   * @param connectionId The connection.
   * @param revisionId The revision.
   * @returns The details (no secret member exists).
   */
  getRelationalDetails(connectionId: string, revisionId: string): Promise<RelationalDetails> {
    return apiFetch<RelationalDetails>(`${CONNS}/${seg(connectionId)}/revisions/${seg(revisionId)}/relational-details`);
  }

  /**
   * Saves the Draft revision's SQL Server details.
   * @param connectionId The connection.
   * @param details The details.
   * @returns The normalised details.
   */
  putRelationalDetails(connectionId: string, details: RelationalDetails): Promise<RelationalDetails> {
    return apiFetch<RelationalDetails>(`${CONNS}/${seg(connectionId)}/draft/relational-details`, { method: 'PUT', body: details });
  }

  /**
   * Requests a relational Test or Discover job.
   * @param connectionId The connection.
   * @param kind test or discover.
   * @returns The Pending job (202).
   */
  requestRelationalJob(connectionId: string, kind: 'test' | 'discover'): Promise<RelationalJob> {
    return apiFetch<RelationalJob>(`${CONNS}/${seg(connectionId)}/relational-jobs`, { method: 'POST', body: { kind } });
  }

  /**
   * Reads a relational job.
   * @param connectionId The connection.
   * @param jobId The job.
   * @returns Its state, result, warnings and the Discover items.
   */
  getRelationalJob(connectionId: string, jobId: string): Promise<RelationalJob> {
    return apiFetch<RelationalJob>(`${CONNS}/${seg(connectionId)}/relational-jobs/${seg(jobId)}`);
  }

  /**
   * Generates draft tools.
   * @param connectionId The approved connection.
   * @param input Optionally the project and the operation keys.
   * @returns The tools made.
   */
  generateDraftTools(connectionId: string, input: { projectId?: string; operationKeys?: string[] }): Promise<DraftToolResult[]> {
    return apiFetch<DraftToolResult[]>(`${CONNS}/${seg(connectionId)}/draft-tools`, { method: 'POST', body: input });
  }
}

/** HTTP-backed `ICredentialScopesClient`. */
export class HttpCredentialScopesClient implements ICredentialScopesClient {
  /**
   * Lists the credential scopes with their allowed hosts.
   * @param targetType Optional target type filter.
   * @returns The scopes.
   */
  list(targetType?: string): Promise<CredentialScope[]> {
    return apiFetch<CredentialScope[]>(`${SCOPES}${targetType ? `?targetType=${encodeURIComponent(targetType)}` : ''}`);
  }

  /**
   * Adds a Pending allowed host.
   * @param targetType The scope's target type.
   * @param scopeName The scope name.
   * @param host The host text.
   * @param port An explicit port, or omitted for the default.
   * @returns The new entry.
   */
  addHost(targetType: string, scopeName: string, host: string, port?: number): Promise<AllowedHostEntry> {
    return apiFetch<AllowedHostEntry>(`${SCOPES}/${seg(targetType)}/${seg(scopeName)}/allowed-hosts`, { method: 'POST', body: port ? { host, port } : { host } });
  }

  /**
   * Approves an entry.
   * @param entryId The entry.
   * @param rowVersion The token sent quoted as `If-Match`.
   * @returns The Active entry.
   */
  approveHost(entryId: string, rowVersion: string): Promise<AllowedHostEntry> {
    return apiFetch<AllowedHostEntry>(`${SCOPES}/allowed-hosts/${seg(entryId)}/approve`, { method: 'POST', headers: { 'If-Match': `"${rowVersion}"` } });
  }

  /**
   * Removes an entry.
   * @param entryId The entry.
   * @param rowVersion The token sent quoted as `If-Match`.
   */
  async removeHost(entryId: string, rowVersion: string): Promise<void> {
    await apiFetch<void>(`${SCOPES}/allowed-hosts/${seg(entryId)}`, { method: 'DELETE', headers: { 'If-Match': `"${rowVersion}"` } });
  }
}
