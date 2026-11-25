/**
 * File: StepRow.tsx
 * One row of the Steps grid and its in-place details (build-run-readability). The row is a table row whose first cell holds the
 * toggle button (`aria-expanded`, Enter and Space work as on any button; a click anywhere on the row toggles too). Expanded, it shows
 * what is recorded for the step: name and node id, start and end, duration, attempts, the error with a plain fix, inputs and outputs
 * in the shared JSON viewer (Show full when cut, withheld notice, masked property names), and for an agent step the agent and version,
 * model calls, tokens, cost, iterations, tool calls and the nested tool call list (newest first, first 5 then "Show all N"; each call
 * expands to its arguments and result). `children` (nested steps) render as the same row one indent deeper, although the server always
 * sends none today. Only recorded fields are shown: nothing is drawn for metrics that are not recorded (per-call duration, refusal
 * reason, model versus tool time). Expansion is held by the parent as a set of keys so it survives the live refreshes.
 */
import { Fragment, type ReactNode } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { Button } from '@/shared/ui';
import { IconChevronDown, IconChevronRight } from '@/shared/ui/icons';
import { formatDuration } from '@/features/studio/domain/runs/runView';
import type { RunIssueDto, RunStepItemDto, RunToolCallDto } from '@/shared/api/IRunStepsClient';
import { PayloadView } from './PayloadView';
import { StepChip } from './StepChip';
import { formatStepTime, formatUsd, stepChips, stepKey, type ChipTone } from './stepFormat';

/** Tool calls shown before "Show all". */
export const TOOL_CALLS_SHOWN = 5;
/** The Runner's own cut of a recorded tool call text. */
const RUNNER_CUT_CHARS = '2,000';

/** Props shared by the row components. */
interface Common {
  runId: string;
  /** Keys of everything expanded (steps, tool calls, "show all" lists). */
  expanded: ReadonlySet<string>;
  onToggle(key: string): void;
}

/** Props of {@link StepRow}. */
export interface StepRowProps extends Common {
  item: RunStepItemDto;
  /** All issues of the run, to derive chips and plain fixes. */
  issues: readonly RunIssueDto[];
  /** Indent level (0 for a top-level step). */
  depth?: number;
}

/** Tone per tool call outcome. */
const CALL_TONE: Readonly<Record<RunToolCallDto['outcome'], ChipTone>> = { succeeded: 'success', refused: 'danger', failed: 'danger' };

/** A key of a tool call's own expansion. */
const callKey = (stepK: string, index: number): string => `${stepK}#tc${index}`;

/** One labelled fact. */
function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col">
      <dt className="text-xs uppercase tracking-wide text-ink-soft">{label}</dt>
      <dd className="m-0 text-sm text-ink">{children}</dd>
    </div>
  );
}

/**
 * A grid row, its details when expanded, and its nested rows.
 * @param props See {@link StepRowProps}.
 * @returns Table rows (a `Fragment`).
 * @remarks
 * Steps:
 * 1. The row shows Time, Step (toggle button, node id), Kind, Outcome chips, the result line, Model ("N calls · $x.xx" or a dash) and Duration.
 * 2. When expanded, a second row spans the table with `StepDetails`.
 * 3. Each entry of `children` renders as another `StepRow` with `depth + 1`.
 */
export function StepRow({ item, issues, depth = 0, runId, expanded, onToggle }: StepRowProps) {
  const key = stepKey(item);
  const open = expanded.has(key);
  const chips = stepChips(item, issues);
  const detailId = `step-detail-${key.replace(/[^a-zA-Z0-9_-]/g, '_')}`;
  return (
    <Fragment>
      <tr
        data-step-key={key}
        data-testid="step-row"
        data-depth={depth}
        onClick={() => onToggle(key)}
        className={`cursor-pointer border-b border-border align-top hover:bg-surface-2 ${open ? 'bg-surface-2' : ''}`}
      >
        <td className="whitespace-nowrap px-3 py-2 text-xs text-ink-soft">{formatStepTime(item.startedAt)}</td>
        <td className="px-3 py-2" style={{ paddingLeft: `${0.75 + depth * 1.25}rem` }}>
          <button
            type="button"
            aria-expanded={open}
            aria-controls={open ? detailId : undefined}
            className="flex items-center gap-1 rounded-sm text-left text-sm font-medium text-ink focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus"
          >
            {open ? <IconChevronDown size={14} aria-hidden /> : <IconChevronRight size={14} aria-hidden />}
            <span className="break-all">{item.nodeId}</span>
            {item.visit > 1 && <span className="text-xs font-normal text-ink-soft">visit {item.visit}</span>}
          </button>
          {item.agent?.agentName && <div className="pl-5 text-xs text-ink-soft">{item.agent.agentName}</div>}
        </td>
        <td className="px-3 py-2 text-sm text-ink">{item.kind}</td>
        <td className="px-3 py-2">
          <div className="flex flex-wrap gap-1">
            {chips.map((c) => (
              <StepChip key={c.label} label={c.label} tone={c.tone} />
            ))}
          </div>
        </td>
        <td className="max-w-0 w-full px-3 py-2 text-sm text-ink">
          <div className="truncate" title={item.resultLine ?? undefined}>
            {item.resultLine ?? '—'}
          </div>
        </td>
        <td className="whitespace-nowrap px-3 py-2 text-sm text-ink">
          {item.agent && item.model ? `${item.model.calls} ${item.model.calls === 1 ? 'call' : 'calls'} · ${formatUsd(item.model.costUsd)}` : '—'}
        </td>
        <td className="whitespace-nowrap px-3 py-2 text-sm text-ink">{item.durationMs === null ? '—' : formatDuration(item.durationMs)}</td>
      </tr>
      {open && (
        <tr className="border-b border-border bg-surface" data-testid="step-detail-row">
          <td colSpan={7} className="px-4 py-3" style={{ paddingLeft: `${1 + depth * 1.25}rem` }}>
            <div id={detailId}>
              <StepDetails item={item} issues={issues} runId={runId} expanded={expanded} onToggle={onToggle} />
            </div>
          </td>
        </tr>
      )}
      {(item.children ?? []).map((child) => (
        <StepRow key={stepKey(child)} item={child} issues={issues} depth={depth + 1} runId={runId} expanded={expanded} onToggle={onToggle} />
      ))}
    </Fragment>
  );
}

/**
 * The details of an expanded step.
 * @param props The step, the run's issues and the expansion state.
 * @returns The facts, error, agent block and payloads.
 * @remarks
 * Steps:
 * 1. Facts: name, node id and type, start, end, duration, attempts.
 * 2. Error category and message, with a plain fix when an issue of this step supplies one.
 * 3. Agent block for an agent step; then the input and output viewers; then the masked property names.
 */
function StepDetails({ item, issues, runId, expanded, onToggle }: StepRowProps) {
  const { runStepsClient } = useClients();
  const fixes = issues.filter((i) => i.nodeId === item.nodeId && i.visit === item.visit && i.fix && i.toolCallIndex == null);
  return (
    <div className="flex flex-col gap-3">
      <dl className="m-0 grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-6">
        <Fact label="Step">
          <span className="break-all font-mono text-xs">{item.nodeId}</span>
        </Fact>
        <Fact label="Type">
          <span className="break-all font-mono text-xs">{item.nodeType}</span>
        </Fact>
        <Fact label="Started">{formatStepTime(item.startedAt)}</Fact>
        <Fact label="Ended">{formatStepTime(item.completedAt)}</Fact>
        <Fact label="Duration">{item.durationMs === null ? '—' : formatDuration(item.durationMs)}</Fact>
        <Fact label="Attempts">{item.maxAttempts ? `${item.attempts} of ${item.maxAttempts}` : String(item.attempts)}</Fact>
      </dl>

      {(item.errorCategory || item.errorMessage) && (
        <div className="rounded-md border border-danger bg-danger-tint px-3 py-2 text-sm text-ink" role="group" aria-label="Error" data-testid="step-error">
          <p className="m-0 font-medium">{item.errorCategory ?? 'Error'}</p>
          {item.errorMessage && <p className="m-0 mt-1 break-words">{item.errorMessage}</p>}
          {fixes.map((f) => (
            <p key={f.code} className="m-0 mt-1" data-testid="step-fix">
              <span className="font-medium">How to fix: </span>
              {f.fix}
            </p>
          ))}
        </div>
      )}

      {item.agent && <AgentBlock item={item} runId={runId} expanded={expanded} onToggle={onToggle} issues={issues} />}

      <div className="grid gap-3 lg:grid-cols-2">
        <PayloadView
          label="Input"
          text={item.input}
          truncated={item.inputTruncated}
          withheld={item.inputWithheld}
          loadFull={(signal) => runStepsClient.getStepPayload(runId, item.nodeId, item.visit, 'input', signal)}
          testId={`step-input-${stepKey(item)}`}
        />
        <PayloadView
          label="Output"
          text={item.output}
          truncated={item.outputTruncated}
          withheld={item.outputWithheld}
          loadFull={(signal) => runStepsClient.getStepPayload(runId, item.nodeId, item.visit, 'output', signal)}
          testId={`step-output-${stepKey(item)}`}
        />
      </div>

      {item.withheldProperties.length > 0 && (
        <p className="m-0 text-xs text-ink-soft" data-testid="step-withheld-properties">
          Masked input values:{' '}
          {item.withheldProperties.map((p) => (
            <span key={p} className="mr-1 rounded-sm bg-warning-tint px-1 font-mono text-warning">
              {p}
            </span>
          ))}
        </p>
      )}
    </div>
  );
}

/**
 * The agent part of an expanded agent step.
 * @param props The step and expansion state.
 * @returns Agent facts and the nested tool call list.
 */
function AgentBlock({ item, runId, expanded, onToggle }: StepRowProps) {
  const agent = item.agent!;
  const model = item.model;
  return (
    <div className="flex flex-col gap-2 rounded-md border border-border p-3" role="group" aria-label="Agent" data-testid="step-agent">
      <dl className="m-0 grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-6">
        <Fact label="Agent">
          {agent.agentName ?? '—'}
          {agent.versionNumber !== null && <span className="ml-1 text-xs text-ink-soft">v{agent.versionNumber}</span>}
        </Fact>
        <Fact label="Model calls">{model ? model.calls : item.usageRecorded ? 0 : '—'}</Fact>
        {model && <Fact label="Tokens in / out">{`${model.promptTokens.toLocaleString()} / ${model.completionTokens.toLocaleString()}`}</Fact>}
        {model && <Fact label="Cost">{formatUsd(model.costUsd)}</Fact>}
        <Fact label="Iterations">{agent.iterationsUsed}</Fact>
        <Fact label="Tool calls">{`${agent.toolCallCount - agent.refusedToolCalls} succeeded, ${agent.refusedToolCalls} refused`}</Fact>
      </dl>
      <ToolCallList calls={agent.toolCalls} stepItem={item} runId={runId} expanded={expanded} onToggle={onToggle} depth={0} />
    </div>
  );
}

/** Props of {@link ToolCallList}. */
interface ToolCallListProps extends Common {
  calls: readonly RunToolCallDto[];
  stepItem: RunStepItemDto;
  depth: number;
}

/**
 * A list of tool calls, newest first, first 5 then "Show all N"; each call expands to its arguments and result; nested calls
 * (a sub-agent's) render one indent deeper through the same component.
 * @param props See {@link ToolCallListProps}.
 * @returns The list, or nothing when there are no calls.
 */
function ToolCallList({ calls, stepItem, runId, expanded, onToggle, depth }: ToolCallListProps) {
  const { runStepsClient } = useClients();
  const stepK = stepKey(stepItem);
  const allKey = `${stepK}#all${depth}`;
  const showAll = expanded.has(allKey);
  if (calls.length === 0) return null;
  // A call the user (or "Go to step") opened stays visible even when it falls beyond the first five.
  const visible = showAll ? calls : calls.filter((c, i) => i < TOOL_CALLS_SHOWN || expanded.has(callKey(stepK, c.index)));
  return (
    <ul className="m-0 flex list-none flex-col gap-1 p-0" style={{ marginLeft: depth > 0 ? '1.25rem' : undefined }} aria-label={depth === 0 ? 'Tool calls' : 'Nested tool calls'}>
      {visible.map((call) => {
        const k = callKey(stepK, call.index);
        const open = expanded.has(k);
        return (
          <li key={k} className="rounded-sm border border-border" data-testid="tool-call">
            <button
              type="button"
              aria-expanded={open}
              onClick={() => onToggle(k)}
              className="flex w-full flex-wrap items-center gap-2 px-2 py-1 text-left text-sm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus"
            >
              {open ? <IconChevronDown size={14} aria-hidden /> : <IconChevronRight size={14} aria-hidden />}
              <span className="font-medium text-ink">{call.toolName}</span>
              <span className="text-xs text-ink-soft">iteration {call.iteration}</span>
              <StepChip label={call.outcome === 'succeeded' ? 'Succeeded' : call.outcome === 'refused' ? 'Refused' : 'Failed'} tone={CALL_TONE[call.outcome]} />
              {call.errorCode && <span className="font-mono text-xs text-ink-soft">{call.errorCode}</span>}
            </button>
            {open && (
              <div className="flex flex-col gap-2 border-t border-border px-3 py-2">
                {call.recordedTruncated && (
                  <p className="m-0 text-xs text-ink-soft" role="note" data-testid="tool-call-runner-cut">
                    Cut by the Runner at {RUNNER_CUT_CHARS} characters when it was recorded.
                  </p>
                )}
                <div className="grid gap-3 lg:grid-cols-2">
                  <PayloadView
                    label="Arguments"
                    text={call.arguments}
                    truncated={call.argumentsTruncated}
                    withheld={call.argumentsWithheld}
                    loadFull={(signal) => runStepsClient.getToolCallPayload(runId, stepItem.nodeId, call.index, stepItem.visit, 'arguments', signal)}
                    testId={`call-args-${k}`}
                  />
                  <PayloadView
                    label="Result"
                    text={call.result}
                    truncated={call.resultTruncated}
                    withheld={call.resultWithheld}
                    loadFull={(signal) => runStepsClient.getToolCallPayload(runId, stepItem.nodeId, call.index, stepItem.visit, 'result', signal)}
                    testId={`call-result-${k}`}
                  />
                </div>
                <ToolCallList calls={call.children} stepItem={stepItem} runId={runId} expanded={expanded} onToggle={onToggle} depth={depth + 1} />
              </div>
            )}
          </li>
        );
      })}
      {!showAll && calls.length > TOOL_CALLS_SHOWN && (
        <li>
          <Button size="sm" variant="ghost" onClick={() => onToggle(allKey)}>
            Show all {calls.length}
          </Button>
        </li>
      )}
    </ul>
  );
}
