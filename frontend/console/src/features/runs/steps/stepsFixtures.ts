/**
 * File: stepsFixtures.ts
 * Test builders for the Steps tab: a step item, a tool call, an issue, a steps page and a fake `IRunStepsClient` whose calls can be inspected.
 */
import { vi } from 'vitest';
import type { IRunStepsClient, RunIssueDto, RunStepItemDto, RunStepsPageDto, RunToolCallDto } from '@/shared/api/IRunStepsClient';

/** A succeeded, non-agent step with no payloads. */
export function makeItem(over: Partial<RunStepItemDto> = {}): RunStepItemDto {
  return {
    nodeId: 'fetch',
    visit: 1,
    nodeType: 'toolkit.http',
    kind: 'Tool',
    state: 'Succeeded',
    outcome: 'Succeeded',
    hasProblems: false,
    startedAt: '2026-11-25T10:00:00Z',
    completedAt: '2026-11-25T10:00:02Z',
    durationMs: 2000,
    attempts: 1,
    maxAttempts: 3,
    errorCategory: null,
    errorMessage: null,
    resultLine: 'HTTP 200, 3 rows',
    model: null,
    usageRecorded: true,
    input: '{"url":"https://example.test"}',
    inputTruncated: false,
    inputWithheld: false,
    output: '{"rows":3}',
    outputTruncated: false,
    outputWithheld: false,
    withheldProperties: [],
    agent: null,
    children: [],
    ...over,
  };
}

/** A tool call of an agent. */
export function makeCall(index: number, over: Partial<RunToolCallDto> = {}): RunToolCallDto {
  return {
    index,
    iteration: 1,
    toolName: `tool-${index}`,
    outcome: 'succeeded',
    errorCode: null,
    arguments: `{"n":${index}}`,
    argumentsTruncated: false,
    argumentsWithheld: false,
    result: '{"ok":true}',
    resultTruncated: false,
    resultWithheld: false,
    recordedTruncated: false,
    children: [],
    ...over,
  };
}

/** An agent step with `calls` tool calls (newest first, like the server). */
export function makeAgentItem(calls: number, over: Partial<RunStepItemDto> = {}): RunStepItemDto {
  const list = Array.from({ length: calls }, (_, i) => makeCall(calls - 1 - i));
  return makeItem({
    nodeId: 'agent1',
    nodeType: 'agent.invoke',
    kind: 'Agent',
    resultLine: 'Done',
    model: { calls: 3, promptTokens: 1200, completionTokens: 300, costUsd: 0.1234 },
    agent: { agentId: 'a1', agentVersionId: 'av1', agentName: 'Data Fetcher', versionNumber: 2, iterationsUsed: 4, toolCallCount: calls, refusedToolCalls: 0, toolCalls: list },
    ...over,
  });
}

/** An issue; its occurrences default to the one place named by nodeId, visit and toolCallIndex. */
export function makeIssue(over: Partial<RunIssueDto> = {}): RunIssueDto {
  const base = { severity: 'Error' as const, code: 'TOOL_REFUSED', message: 'A tool call was refused.', nodeId: 'fetch', visit: 1, toolCallIndex: null, action: 'goToStep' as const, fix: null, count: 1, ...over };
  return { ...base, occurrences: over.occurrences ?? [{ nodeId: base.nodeId, visit: base.visit, toolCallIndex: base.toolCallIndex ?? null }] };
}

/** A page of steps. */
export function makePage(items: RunStepItemDto[], over: Partial<RunStepsPageDto> = {}): RunStepsPageDto {
  return {
    isTerminal: true,
    totals: { steps: items.length, agentSteps: items.filter((i) => i.agent).length, modelCalls: 0, costUsd: 0, durationMs: 5000 },
    issues: [],
    items,
    page: 1,
    pageSize: 25,
    totalCount: items.length,
    ...over,
  };
}

/** A fake client; `getSteps` resolves to `page` unless a function is given. */
export function makeStepsClient(page: RunStepsPageDto | (() => RunStepsPageDto) = makePage([makeItem()])): IRunStepsClient & {
  getSteps: ReturnType<typeof vi.fn>;
  getStepPayload: ReturnType<typeof vi.fn>;
  getToolCallPayload: ReturnType<typeof vi.fn>;
} {
  return {
    getSteps: vi.fn(async () => (typeof page === 'function' ? page() : page)),
    getStepPayload: vi.fn(async () => ({ text: '{"full":true}', withheld: false })),
    getToolCallPayload: vi.fn(async () => ({ text: '{"fullCall":true}', withheld: false })),
  };
}
