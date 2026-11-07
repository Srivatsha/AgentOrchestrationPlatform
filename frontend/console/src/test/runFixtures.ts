/**
 * File: runFixtures.ts
 * Builders for the run-shaped data the Execution console tests need: a `RunSummary` (list/detail
 * summary) and a Studio `RunTimelineDto`, each with sensible defaults and a per-test override.
 * Test-only; lives beside `fakeClients.ts`.
 */
import type { RunSummary } from '../api/types';
import type { RunTimelineDto } from '../studio/domain/runs/runView';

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
