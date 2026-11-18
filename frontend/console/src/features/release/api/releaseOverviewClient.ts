// File: releaseOverviewClient.ts
// The release console's READ-ONLY client for the Registry's tenant-wide overview: per workflow, the
// latest draft and the version live in each environment. It is deliberately separate from the write
// clients (promotion, versions restore, triggers) so the Environments page can only ever read
// (interface segregation, spec §1). The tenant comes from the bearer token; no tenant or user id is
// sent. The environment list is whatever the server returns, in the order to render: this client and
// the pages built on it name no environment themselves.

import { apiFetch } from '@/shared/api/httpClient';
import { API_BASE_URL } from '@/features/studio/api/config';

/** The newest draft of a workflow, as the overview reports it. */
export interface LatestDraftDto {
  versionId: string;
  versionNumber: number;
  createdAtUtc: string;
  authorId: string;
  /** Null when the author's display name could not be resolved. */
  authorDisplayName: string | null;
}

/** What is live in one environment of one workflow. */
export interface EnvironmentLiveDto {
  environment: string;
  /** Null when nothing is live in this environment. */
  versionId: string | null;
  versionNumber: number | null;
  promotedAtUtc: string | null;
  promotedBy: string | null;
  promotedByDisplayName: string | null;
  /** True when the latest draft is newer than the version live here. */
  draftAheadOfLive: boolean;
}

/** One workflow row of the overview. */
export interface ReleaseOverviewItemDto {
  workflowId: string;
  name: string;
  projectId: string | null;
  /** Absent or null when the workflow has no project or the caller cannot reach it. */
  projectName?: string | null;
  latestDraft: LatestDraftDto | null;
  environments: EnvironmentLiveDto[];
}

/** One page of the overview. */
export interface ReleaseOverviewPageDto {
  /** The environment codes, in the order to render columns. */
  environments: string[];
  items: ReleaseOverviewItemDto[];
  /** Opaque cursor for the next page, or null on the last page. */
  nextCursor: string | null;
}

/** Filter and paging inputs for one overview request. */
export interface ReleaseOverviewQuery {
  /** Restrict to one project; null/absent means all projects. */
  projectId?: string | null;
  pageSize?: number;
  cursor?: string | null;
}

/** Read-only contract for the release overview. */
export interface IReleaseOverviewClient {
  /** Reads one page. Throws `ApiError` (400 for a bad cursor, 403 when not permitted). */
  getOverview(query?: ReleaseOverviewQuery): Promise<ReleaseOverviewPageDto>;
}

/** The real HTTP implementation. */
export class HttpReleaseOverviewClient implements IReleaseOverviewClient {
  /**
   * Reads one overview page from the Registry.
   *
   * Steps:
   * 1. Put only the set filters (projectId, pageSize, cursor) in the query string.
   * 2. GET the Registry's release-overview route through apiFetch (bearer token attached).
   */
  getOverview(query: ReleaseOverviewQuery = {}): Promise<ReleaseOverviewPageDto> {
    const params = new URLSearchParams();
    if (query.projectId) params.set('projectId', query.projectId);
    if (query.pageSize !== undefined) params.set('pageSize', String(query.pageSize));
    if (query.cursor) params.set('cursor', query.cursor);
    const qs = params.toString();
    return apiFetch<ReleaseOverviewPageDto>(`${API_BASE_URL}/api/v1/workflows/release-overview${qs ? `?${qs}` : ''}`);
  }
}
