/**
 * File: runFixtures.ts
 * Builders for the run-shaped data the Execution console tests need: a `RunSummary` (list/detail
 * summary) and a Studio `RunTimelineDto`, each with sensible defaults and a per-test override.
 * Test-only; lives beside `fakeClients.ts`.
 */
import type { RunSummary } from '@/shared/api/types';
import type { RunStepDetailsDto } from '@/shared/api/IRunStepDetailsClient';
import type { RunNodeStepDto, RunTimelineDto } from '@/features/studio/domain/runs/runView';
import type { WorkflowGraph } from '@/features/studio/domain/types';

/** An approval workflow graph used by the run visualizer tests: intake, check (a decision), fix (loops back), approve (a person), done. */
export const VIZ_GRAPH: WorkflowGraph = {
  startNodeId: 'intake',
  nodes: [
    { nodeId: 'intake', nodeType: 'toolkit.http', displayName: 'Intake', properties: {} },
    { nodeId: 'check', nodeType: 'decision', displayName: 'Check', properties: {} },
    { nodeId: 'fix', nodeType: 'transform.set', displayName: 'Fix', properties: {} },
    { nodeId: 'approve', nodeType: 'approval.human', displayName: 'Approve', properties: {} },
    { nodeId: 'done', nodeType: 'terminal', displayName: 'Done', properties: {} },
  ],
  edges: [
    { edgeId: 'e-intake-check', fromNodeId: 'intake', toNodeId: 'check', conditionType: 'Always' },
    { edgeId: 'e-check-fix', fromNodeId: 'check', toNodeId: 'fix', conditionType: 'OnFailure' },
    { edgeId: 'e-fix-check', fromNodeId: 'fix', toNodeId: 'check', conditionType: 'Always' },
    { edgeId: 'e-check-approve', fromNodeId: 'check', toNodeId: 'approve', conditionType: 'OnSuccess' },
    { edgeId: 'e-approve-done', fromNodeId: 'approve', toNodeId: 'done', conditionType: 'Always' },
  ],
};

/**
 * Builds one timeline step.
 * @param nodeId The node.
 * @param state The step's state.
 * @param offsetSeconds Seconds after a fixed start, so steps order by start time.
 * @param over Fields to replace.
 */
export function makeStep(nodeId: string, state: RunNodeStepDto['state'], offsetSeconds: number, over: Partial<RunNodeStepDto> = {}): RunNodeStepDto {
  const base = Date.parse('2026-01-01T00:00:00Z');
  return {
    nodeId,
    nodeType: nodeId === 'approve' ? 'approval.human' : 'toolkit.http',
    visit: 1,
    state,
    startedAt: new Date(base + offsetSeconds * 1000).toISOString(),
    completedAt: state === 'Succeeded' || state === 'Failed' ? new Date(base + offsetSeconds * 1000 + 800).toISOString() : null,
    summary: null,
    errorCategory: null,
    errorMessage: null,
    ...over,
  };
}

/**
 * Builds a run summary.
 * @param over Fields to replace on the default (a running run of "Claims intake" v3).
 */
export function makeRun(over: Partial<RunSummary> = {}): RunSummary {
  return {
    runId: '0f420654-ddab-4ae9-b7af-233099a94048',
    status: 'Running',
    workflowVersionId: 'ver-1',
    startedAt: new Date('2026-01-01T00:00:00Z'),
    completedAt: null,
    outputPayloadJson: null,
    workflowId: 'wf-1',
    workflowName: 'Claims intake',
    workflowVersionNumber: 3,
    projectId: 'p-1',
    projectName: 'Claims',
    trigger: 'Manual',
    rerunOfRunId: null,
    cancellationRequested: false,
    cancellationRequestedAt: null,
    inputPayloadJson: '{"claim":48213}',
    workflowDeleted: false,
    outputWithheld: false,
    inputWithheld: false,
    failedStepId: null,
    failedStepName: null,
    failureReason: null,
    startedBy: { kind: 'Person', label: 'Priya Nair', isRerun: false },
    ranOn: null,
    resumedOn: null,
    ...over,
  };
}

/**
 * Builds a run timeline as the Gateway returns it.
 * @param over Fields to replace on the default (a running run with no steps yet).
 */
export function makeTimeline(over: Partial<RunTimelineDto> = {}): RunTimelineDto {
  return {
    runId: '0f420654-ddab-4ae9-b7af-233099a94048',
    status: 'Running',
    isTerminal: false,
    outcome: null,
    outcomeSummary: null,
    finalNodeId: null,
    startedAt: new Date(Date.now() - 5000).toISOString(),
    completedAt: null,
    nodes: [],
    approval: null,
    waitingUntilUtc: null,
    historyAvailable: true,
    cancellationRequested: false,
    inputPayloadJson: '{"claim":48213}',
    ...over,
  };
}

/**
 * Builds a step details response (a finished step that retried nothing and made no LLM calls by default).
 * @param over Fields to replace.
 * @returns The details DTO.
 */
export function makeStepDetails(over: Partial<RunStepDetailsDto> = {}): RunStepDetailsDto {
  return {
    runId: '0f420654-ddab-4ae9-b7af-233099a94048',
    nodeId: 'check',
    visit: 1,
    nodeType: 'toolkit.http',
    state: 'Succeeded',
    startedAt: '2026-01-01T00:00:01Z',
    completedAt: '2026-01-01T00:00:02Z',
    input: '{"claimId":"c-1"}',
    inputTruncated: false,
    inputWithheld: false,
    output: '{"ok":true}',
    outputTruncated: false,
    outputWithheld: false,
    attempts: [{ attempt: 1, maxAttempts: null, startedAt: '2026-01-01T00:00:01Z', completedAt: '2026-01-01T00:00:02Z', outcome: 'Succeeded', errorCategory: null, errorMessage: null }],
    usageRecorded: true,
    usage: null,
    ...over,
  };
}
