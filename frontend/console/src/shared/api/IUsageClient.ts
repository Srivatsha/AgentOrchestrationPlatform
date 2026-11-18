/**
 * File: IUsageClient.ts
 * Added 2026-11-12 (build-llm-provider-settings). The Console's view of `GET /api/v1/usage`: LLM tokens
 * and cost aggregated by project, user, model and/or day over a UTC date range.
 */

/** A dimension the report can be grouped by. */
export type UsageGroup = 'project' | 'user' | 'model' | 'day';

/** One aggregated row; dimensions not grouped by are null. */
export interface UsageRow {
  projectId: string | null;
  projectName: string | null;
  userId: string | null;
  userDisplayName: string | null;
  provider: string | null;
  model: string | null;
  day: string | null;
  promptTokens: number;
  completionTokens: number;
  costUsd: number;
  callCount: number;
}

/** Totals over the same filter as the rows. */
export interface UsageTotals {
  promptTokens: number;
  completionTokens: number;
  costUsd: number;
  callCount: number;
}

/** The usage report. */
export interface UsageReport {
  from: string;
  to: string;
  groupBy: string[];
  rows: UsageRow[];
  totals: UsageTotals;
}

/** What to ask for. */
export interface UsageQuery {
  /** First UTC day, yyyy-MM-dd. */
  from: string;
  /** Last UTC day, yyyy-MM-dd. */
  to: string;
  /** Restrict to one project; omit for the whole tenant. */
  projectId?: string;
  groupBy: readonly UsageGroup[];
}

/** Reads the usage report. */
export interface IUsageClient {
  /** Fetches the report. Throws `ApiError` on a non-2xx response. */
  getUsage(query: UsageQuery): Promise<UsageReport>;
}
