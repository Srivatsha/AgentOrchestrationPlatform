/**
 * File: IRunStepsClient.ts
 * The contract for the run page's Steps tab (build-run-readability): one paged read of a run's steps with header totals and
 * issues, and two routes that return a step's or a tool call's full text for "Show full". All under
 * `/api/v1/runs/{runId}`; shapes follow `RunReadabilityContracts.cs` (camelCase). Text arrives already masked and redacted;
 * every capped field has its own truncated flag. A run or step the caller cannot reach is the same 404 as a missing one.
 */

/** Issue severity. */
export type RunIssueSeverity = 'Error' | 'Warning' | 'Note';

/** What the action on an issue row does. */
export type RunIssueAction = 'goToStep' | 'howToFix' | 'showFull';

/** Kinds of step the grid can filter by. */
export type RunStepKind = 'Agent' | 'Tool' | 'Rule' | 'Decision' | 'Transform' | 'Approval' | 'End' | 'Other';

/** Header totals of a run. */
export interface RunStepsTotalsDto {
  steps: number;
  agentSteps: number;
  modelCalls: number;
  costUsd: number;
  durationMs: number;
}

/** One place an issue happened (newest first; the list holds at most 50 although `count` is the true total). */
export interface RunIssueOccurrenceDto {
  nodeId: string;
  visit: number;
  toolCallIndex: number | null;
}

/** One issue of a run. */
export interface RunIssueDto {
  severity: RunIssueSeverity;
  code: string;
  message: string;
  nodeId: string;
  visit: number;
  toolCallIndex?: number | null;
  action: RunIssueAction;
  fix?: string | null;
  count: number;
  /** Where the issue happened; a step shows an issue chip only when one of these points at it. */
  occurrences: RunIssueOccurrenceDto[];
}

/** Model usage of one step. */
export interface RunStepModelDto {
  calls: number;
  promptTokens: number;
  completionTokens: number;
  costUsd: number;
}

/** One agent tool call (recursive: a sub-agent's calls are its children). */
export interface RunToolCallDto {
  /** Recorded order (use for the payload route); the list is newest first. */
  index: number;
  iteration: number;
  toolName: string;
  /** The readable name of the called agent or capability (HTTP field CalleeName); null or absent when the call is an ordinary tool. */
  calleeName?: string | null;
  outcome: 'succeeded' | 'refused' | 'failed';
  errorCode?: string | null;
  arguments: string | null;
  argumentsTruncated: boolean;
  argumentsWithheld: boolean;
  result: string | null;
  resultTruncated: boolean;
  resultWithheld: boolean;
  /** The Runner itself cut the recorded text at 2,000 characters. */
  recordedTruncated: boolean;
  children: RunToolCallDto[];
}

/**
 * One delegated call of an agent step (build-agents-as-tools). The server fills it from the Runner's call records, never from the model's text:
 * there is no input, result or model-turn text here by design.
 */
export interface RunStepTreeCallDto {
  callId: string;
  /** The calling call; the step's own record, or a call that is not in the list, means "directly under the step". */
  parentCallId: string | null;
  agentName: string | null;
  versionNumber: number;
  /** The callee's kind code (the screen never shows it). */
  kind: string;
  /** Levels below the step's agent (0 is the step's own record). Used to nest, never shown. */
  depth: number;
  /** completed, failed or refused. */
  state: string;
  /** The refusal or failure code, or null. */
  refusalCode: string | null;
  inputTokens: number;
  outputTokens: number;
  costUsd: number;
  durationMs: number;
}

/** The delegated calls of an agent step; null or absent when the agent called no one. */
export interface RunStepAgentTreeDto {
  calls: RunStepTreeCallDto[];
  /** True when the Runner dropped calls past its cap. */
  truncated: boolean;
}

/** The agent part of an agent step. */
export interface RunStepAgentDto {
  /** The step's delegated calls; null or absent when none (and from an older server). */
  agentTree?: RunStepAgentTreeDto | null;
  agentId: string | null;
  agentVersionId: string | null;
  agentName: string | null;
  versionNumber: number | null;
  iterationsUsed: number;
  toolCallCount: number;
  refusedToolCalls: number;
  toolCalls: RunToolCallDto[];
}

/** One drawn line of a Router step. */
export interface RunStepRouterLineDto {
  name: string;
  description: string | null;
  /** True for the line the run took. */
  taken: boolean;
}

/**
 * The decision of a Router step (nodeType agent.router; null for every other step). `reason` is the agent's own words (untrusted text: show it as plain text only) and
 * is the word fallback when the fallback was taken; `cause` is plain text and set only then.
 */
export interface RunStepRouterDto {
  line: string;
  reason: string | null;
  fallbackUsed: boolean;
  cause: string | null;
  fallbackLine: string | null;
  status: 'succeeded' | 'needs_review' | 'fallback' | string | null;
  lines: RunStepRouterLineDto[];
}

/** One step visit. */
export interface RunStepItemDto {
  nodeId: string;
  visit: number;
  nodeType: string;
  kind: RunStepKind;
  state: string;
  outcome: string;
  hasProblems: boolean;
  startedAt: string;
  completedAt: string | null;
  durationMs: number | null;
  attempts: number;
  maxAttempts: number | null;
  errorCategory: string | null;
  errorMessage: string | null;
  resultLine: string | null;
  model: RunStepModelDto | null;
  usageRecorded: boolean;
  input: string | null;
  inputTruncated: boolean;
  inputWithheld: boolean;
  output: string | null;
  outputTruncated: boolean;
  outputWithheld: boolean;
  withheldProperties: string[];
  agent: RunStepAgentDto | null;
  /** The Router decision of an agent.router step; null or absent for other steps (and from an older server). */
  router?: RunStepRouterDto | null;
  /** Reserved for nested steps; always empty today. */
  children?: RunStepItemDto[];
}

/** Response of the steps route. */
export interface RunStepsPageDto {
  isTerminal: boolean;
  totals: RunStepsTotalsDto;
  issues: RunIssueDto[];
  items: RunStepItemDto[];
  page: number;
  pageSize: number;
  totalCount: number;
}

/** What the grid asks for. */
export interface RunStepsQuery {
  page: number;
  pageSize: number;
  outcome: 'all' | 'problems';
  /** Empty for every kind. */
  kind: RunStepKind | '';
  /** Free text (at most 100 characters); empty for none. */
  q: string;
}

/** Response of both full-payload routes. */
export interface RunPayloadDto {
  text: string | null;
  withheld: boolean;
}

/** Reads the Steps tab data. */
export interface IRunStepsClient {
  /** Reads one page of steps with totals and issues. Throws `ApiError` (403, 404, 400). */
  getSteps(runId: string, query: RunStepsQuery, signal?: AbortSignal): Promise<RunStepsPageDto>;
  /** Reads a step's full input or output text. */
  getStepPayload(runId: string, nodeId: string, visit: number, part: 'input' | 'output', signal?: AbortSignal): Promise<RunPayloadDto>;
  /** Reads a tool call's full arguments or result text. */
  getToolCallPayload(runId: string, nodeId: string, index: number, visit: number, part: 'arguments' | 'result', signal?: AbortSignal): Promise<RunPayloadDto>;
}
