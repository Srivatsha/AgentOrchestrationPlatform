// File: versionsClient.ts
// Studio's client for a workflow's version history on the real Workflow Registry: list versions,
// read one (with its graph), read the head (newest version, the one the editor opens and the base
// for conflict detection), restore an old version as a new draft, and read the promotion overview.
// Same pattern as workflowDefinitionClient.ts: calls through the Console's `apiFetch` (signed-in
// bearer token attached) against the Registry's absolute base URL. Identity (who restored, who
// authored) is never sent - the Registry reads it from the token.

import { apiFetch } from '@/shared/api/httpClient';
import { fromGraphDocumentJson, type GraphDocumentHttpResponseJson } from '../domain/serialization/graphDocumentMapper';
import type { WorkflowGraph } from '../domain/types';
import { API_BASE_URL } from './config';

/** An environment code as the Registry reports it (from its configured environment list, e.g. Dev, Staging, Prod). Not a closed union: the server owns the list. */
export type EnvironmentName = string;

/** One row of version history, matching `WorkflowVersionSummaryHttpDto`. */
export interface VersionSummary {
  versionId: string;
  versionNumber: number;
  status: 'Draft' | 'Promoted' | 'Archived';
  authorId: string;
  /** Null when the author's display name could not be resolved. */
  authorDisplayName: string | null;
  createdAtUtc: string;
  /** Environments this version is currently live in. */
  environments: EnvironmentName[];
  /** True for the newest version. */
  isHead: boolean;
}

/** A version together with its graph, already parsed into Studio's own model. */
export interface VersionDetail {
  version: VersionSummary;
  graph: WorkflowGraph;
}

/** Which version is live in one environment. */
export interface EnvironmentState {
  environment: EnvironmentName;
  versionId: string | null;
  versionNumber: number | null;
  promotedAtUtc: string | null;
  /** Whether a change here must be approved by someone other than the version's author. Comes from the server's configuration. */
  requiresSeparateApprover: boolean;
}

/** One promote/rollback audit entry. */
export interface PromotionHistoryEntry {
  action: 'Promote' | 'Rollback';
  environment: EnvironmentName;
  fromVersionNumber: number | null;
  toVersionNumber: number;
  performedBy: string;
  performedByDisplayName: string | null;
  performedAtUtc: string;
}

/** Everything the promotion panel renders. */
export interface PromotionOverview {
  environments: EnvironmentState[];
  history: PromotionHistoryEntry[];
}

/** Whether one version could be promoted, and what promoting it would grant. Promotion enforces the same check. */
export interface PromotionCheck {
  /** `field` is the property or input field at fault when the server knows it (AGENT_INPUT_MISMATCH names the agent step's input field). */
  issues: { code: string; message: string; nodeId: string | null; field?: string | null }[];
  credentialScopes: { targetType: string; scopeName: string }[];
}

/** Wire shape of a version-with-graph response. */
interface VersionDetailJson {
  version: VersionSummary;
  graph: GraphDocumentHttpResponseJson;
}

/** Contract for reading version history from the Registry. */
export interface IVersionsClient {
  /** Lists every version, newest first. */
  listVersions(workflowId: string): Promise<VersionSummary[]>;
  /** Reads one version with its graph. Throws `ApiError` (404) if it is not visible. */
  getVersion(workflowId: string, versionId: string): Promise<VersionDetail>;
  /** Reads the newest version of any status, or null if nothing was ever saved. */
  getHead(workflowId: string): Promise<VersionDetail | null>;
  /** Saves an old version's graph as a NEW draft version and returns it (the old one is untouched). */
  restoreVersion(workflowId: string, versionId: string): Promise<VersionDetail>;
  /** Reads the live version and review rule per environment, and recent promotion history. */
  getPromotionOverview(workflowId: string): Promise<PromotionOverview>;
  /** Reads what blocks promoting a version, and the credential scopes promoting it would grant. */
  getPromotionCheck(workflowId: string, versionId: string): Promise<PromotionCheck>;
}

/** Converts the wire shape to Studio's model. */
function toDetail(json: VersionDetailJson): VersionDetail {
  return { version: json.version, graph: fromGraphDocumentJson(json.graph) };
}

/** The real HTTP implementation. */
export class HttpVersionsClient implements IVersionsClient {
  /** @inheritdoc */
  listVersions(workflowId: string): Promise<VersionSummary[]> {
    return apiFetch<VersionSummary[]>(`${API_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}/versions`);
  }

  /** @inheritdoc */
  async getVersion(workflowId: string, versionId: string): Promise<VersionDetail> {
    const json = await apiFetch<VersionDetailJson>(
      `${API_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}/versions/${encodeURIComponent(versionId)}`,
    );
    return toDetail(json);
  }

  /** @inheritdoc */
  async getHead(workflowId: string): Promise<VersionDetail | null> {
    const json = await apiFetch<VersionDetailJson | undefined>(
      `${API_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}/versions/head`,
    );
    return json ? toDetail(json) : null;
  }

  /** @inheritdoc */
  async restoreVersion(workflowId: string, versionId: string): Promise<VersionDetail> {
    const json = await apiFetch<VersionDetailJson>(
      `${API_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}/versions/${encodeURIComponent(versionId)}/restore`,
      { method: 'POST' },
    );
    return toDetail(json);
  }

  /** @inheritdoc */
  getPromotionOverview(workflowId: string): Promise<PromotionOverview> {
    return apiFetch<PromotionOverview>(`${API_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}/promotions`);
  }

  /** @inheritdoc */
  getPromotionCheck(workflowId: string, versionId: string): Promise<PromotionCheck> {
    return apiFetch<PromotionCheck>(
      `${API_BASE_URL}/api/v1/workflows/${encodeURIComponent(workflowId)}/versions/${encodeURIComponent(versionId)}/promotion-check`,
    );
  }
}
