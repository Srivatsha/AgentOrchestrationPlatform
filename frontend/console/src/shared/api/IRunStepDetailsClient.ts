/**
 * File: IRunStepDetailsClient.ts
 * The contract for reading one run step's own details (input, output, attempts, LLM usage) from the
 * Gateway: `GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N`. Separate from the timeline client because
 * the timeline is polled and must never carry payloads (ISP). The payloads arrive already redacted and
 * cut at 8,000 characters; there is no unredacted variant.
 * Updated 2026-11-11 (build-asset-secrets): withheldProperties.
 */

/** State of a step, the same vocabulary as the run timeline. */
export type StepDetailState = 'Running' | 'Succeeded' | 'Failed' | 'Waiting' | 'WaitingOnApproval';

/** One try of a step's activity. */
export interface StepAttemptDto {
  attempt: number;
  /** Null when the recorded attempt predates the retry policy fields (unknown). */
  maxAttempts: number | null;
  startedAt: string;
  completedAt: string | null;
  outcome: string;
  errorCategory: string | null;
  errorMessage: string | null;
}

/** One recorded LLM call made by the step. */
export interface StepUsageCallDto {
  provider: string;
  model: string;
  promptTokens: number;
  completionTokens: number;
  costUsd: number;
  recordedAt: string;
}

/** LLM usage for the step: the calls (possibly only the first N) and totals over all of them. */
export interface StepUsageDto {
  calls: StepUsageCallDto[];
  callCount: number;
  totalPromptTokens: number;
  totalCompletionTokens: number;
  totalCostUsd: number;
}

/** The step details response. */
export interface RunStepDetailsDto {
  runId: string;
  nodeId: string;
  visit: number;
  nodeType: string;
  state: StepDetailState;
  startedAt: string;
  completedAt: string | null;
  /** Redacted JSON text (not valid JSON when `inputTruncated`), or null when the step had none. */
  input: string | null;
  inputTruncated: boolean;
  /** True when redaction failed and the input is withheld for safety (distinct from "none"). */
  inputWithheld: boolean;
  output: string | null;
  outputTruncated: boolean;
  outputWithheld: boolean;
  /** Never empty. */
  attempts: StepAttemptDto[];
  /** Top-level input properties whose value is a withheld secret asset (they read "[secret withheld]"). May be absent on older servers: treat as empty. */
  withheldProperties?: string[];
  /** False when usage was not recorded for this run at all (an older run); true otherwise. */
  usageRecorded: boolean;
  /** Null with `usageRecorded` true means the step made no LLM calls. */
  usage: StepUsageDto | null;
}

/** Reads one step's details. */
export interface IRunStepDetailsClient {
  /**
   * Reads a step's details. Throws `ApiError`: 403 (no permission), 404 (one generic not found), 400.
   * @param runId The run.
   * @param nodeId The step's node.
   * @param visit The visit number from the timeline (1 for a node that ran once).
   * @param signal Aborts the request.
   */
  getStepDetails(runId: string, nodeId: string, visit: number, signal?: AbortSignal): Promise<RunStepDetailsDto>;
}
