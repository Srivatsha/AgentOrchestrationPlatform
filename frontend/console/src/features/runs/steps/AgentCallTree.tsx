/**
 * File: AgentCallTree.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). The "Called agents" tree inside an agent step on the run page. It draws the delegated calls the Runner recorded for the step
 * (`agent.agentTree`), nested by parent: one line per call with the agent's name, a small "agent" chip, a status chip (a tick and "Done" for a completed call; a short word such
 * as "Loop blocked" or "Timed out" for a refusal or failure) and the duration at the right. The step itself is open (its direct calls show); every call that called others is
 * collapsed until its chevron is pressed. Pressing a name opens its details: tokens and cost, and for a refused or failed call one short sentence under "Why". There is no
 * Input, Result or model-turn list because the platform deliberately never stores prompts, inputs or outputs of a delegated call. Nothing is parsed from output text, no code or
 * depth number is shown, and every string is drawn as plain text through React, never as HTML. The words for codes come from agentCallWords.ts (generic fallback for unknown codes).
 */
import type { RunStepTreeCallDto } from '@/shared/api/IRunStepsClient';
import { formatDuration } from '@/features/studio/domain/runs/runView';
import { IconCheck, IconChevronDown, IconChevronRight } from '@/shared/ui/icons';
import { callWord } from './agentCallWords';
import { StepChip } from './StepChip';
import { formatUsd } from './stepFormat';
import type { ChipTone } from './stepFormat';

/** One node of the built tree. */
export interface CallNode {
  call: RunStepTreeCallDto;
  children: CallNode[];
}

/**
 * Nests the flat call list by parent.
 * @param calls The calls in the order the server sent them (the order they finished).
 * @returns The calls directly under the step, each with its own children, in the same order.
 * @remarks
 * Steps:
 * 1. A call at depth 0 is the step's own record: it is not drawn, and its children count as directly under the step.
 * 2. A call whose parent is missing from the list (or is the step's own record) attaches at the top.
 * 3. A call whose parent chain loops back to itself (bad data) also attaches at the top, so nothing vanishes and nothing loops forever.
 */
export function buildCallTree(calls: readonly RunStepTreeCallDto[]): CallNode[] {
  const own = new Set(calls.filter((c) => c.depth === 0).map((c) => c.callId));
  const drawn = calls.filter((c) => c.depth !== 0);
  const byId = new Map(drawn.map((c) => [c.callId, c]));
  const nodes = new Map<string, CallNode>(drawn.map((c) => [c.callId, { call: c, children: [] }]));
  /** True when following parents from this call returns to it. */
  const loops = (c: RunStepTreeCallDto): boolean => {
    const seen = new Set<string>([c.callId]);
    let parent = c.parentCallId;
    while (parent && byId.has(parent) && !own.has(parent)) {
      if (seen.has(parent)) return true;
      seen.add(parent);
      parent = byId.get(parent)!.parentCallId;
    }
    return false;
  };
  const top: CallNode[] = [];
  for (const c of drawn) {
    const node = nodes.get(c.callId)!;
    const parent = c.parentCallId && !own.has(c.parentCallId) && byId.has(c.parentCallId) && !loops(c) ? nodes.get(c.parentCallId) : undefined;
    (parent ? parent.children : top).push(node);
  }
  return top;
}

/** The status chip of a call: label and tone, plus whether it is a tick. */
function statusOf(call: RunStepTreeCallDto): { label: string; tone: ChipTone; tick: boolean } {
  if (call.state === 'completed') return { label: 'Done', tone: 'success', tick: true };
  if (call.state === 'refused') return { label: callWord(call.refusalCode, 'refused').word, tone: 'warning', tick: false };
  if (call.state === 'failed') return { label: callWord(call.refusalCode, 'failed').word, tone: 'danger', tick: false };
  // Any other state (including the server's "unknown") shows the generic word; the server's own word is never drawn.
  return { label: 'Unknown', tone: 'info', tick: false };
}

/** Props of {@link AgentCallTree}. */
export interface AgentCallTreeProps {
  calls: readonly RunStepTreeCallDto[];
  /** True when the Runner dropped calls past its cap. */
  truncated: boolean;
  /** The step's key (for the expansion keys held by the page). */
  stepKey: string;
  /** Keys the page holds as open (details and children). */
  expanded: ReadonlySet<string>;
  /** Flips a key. */
  onToggle(key: string): void;
}

/**
 * The tree.
 * @param props See {@link AgentCallTreeProps}.
 * @returns A labelled group of nested lines, or nothing when there is nothing to draw.
 * @remarks
 * Steps:
 * 1. Build the nesting. Draw the top level always; draw a call's children only while its chevron key is open.
 * 2. Each line: chevron (only when it has children), the name as a button for the details, the "agent" chip, the status chip, the duration.
 * 3. The details (key open): "Tokens and cost" always, "Why" for a refused or failed call.
 * 4. When the Runner dropped calls, say so in one small line.
 */
export function AgentCallTree({ calls, truncated, stepKey, expanded, onToggle }: AgentCallTreeProps) {
  const roots = buildCallTree(calls);
  if (roots.length === 0 && !truncated) return null;
  return (
    <div className="flex flex-col gap-1 border-t border-border p-3" role="group" aria-label="Called agents" data-testid="agent-call-tree">
      {roots.length > 0 && (
        <ul className="m-0 flex list-none flex-col gap-1 p-0">
          {roots.map((n) => (
            <CallLine key={n.call.callId} node={n} stepKey={stepKey} expanded={expanded} onToggle={onToggle} />
          ))}
        </ul>
      )}
      {truncated && (
        <p className="m-0 text-xs text-ink-muted" data-testid="agent-call-tree-truncated">
          More not shown.
        </p>
      )}
    </div>
  );
}

/** One line of the tree with its details and children. */
function CallLine({ node, stepKey, expanded, onToggle }: { node: CallNode; stepKey: string } & Pick<AgentCallTreeProps, 'expanded' | 'onToggle'>) {
  const { call, children } = node;
  const kidsKey = `${stepKey}#kids-${call.callId}`;
  const infoKey = `${stepKey}#call-${call.callId}`;
  const kidsOpen = expanded.has(kidsKey);
  const infoOpen = expanded.has(infoKey);
  const status = statusOf(call);
  const word = call.state === 'refused' || call.state === 'failed' ? callWord(call.refusalCode, call.state) : null;
  const name = call.agentName && call.agentName.trim() !== '' ? call.agentName : 'An agent';
  return (
    <li data-testid="agent-call" className="rounded-sm border border-border">
      <div className="flex flex-wrap items-center gap-2 px-2 py-1 text-sm">
        {children.length > 0 ? (
          <button
            type="button"
            aria-expanded={kidsOpen}
            aria-label={`${kidsOpen ? 'Hide' : 'Show'} agents called by ${name}`}
            onClick={() => onToggle(kidsKey)}
            className="flex-none rounded-sm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus"
          >
            {kidsOpen ? <IconChevronDown size={14} aria-hidden /> : <IconChevronRight size={14} aria-hidden />}
          </button>
        ) : (
          <span aria-hidden className="inline-block w-3.5 flex-none" />
        )}
        <button
          type="button"
          aria-expanded={infoOpen}
          onClick={() => onToggle(infoKey)}
          className="min-w-0 rounded-sm text-left font-medium text-ink focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus"
        >
          {name}
        </button>
        <span className="rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs text-ink-muted">agent</span>
        <span className="inline-flex items-center gap-1" data-testid="agent-call-status">
          {status.tick && <IconCheck size={14} aria-hidden className="text-success" />}
          <StepChip label={status.label} tone={status.tone} title={word?.why} />
        </span>
        <span className="ml-auto text-xs tabular-nums text-ink-soft">{formatDuration(call.durationMs)}</span>
      </div>
      {infoOpen && (
        <dl className="m-0 flex flex-col gap-1 border-t border-border px-3 py-2 text-sm" data-testid="agent-call-details">
          <div>
            <dt className="text-xs font-medium text-ink-muted">Tokens and cost</dt>
            <dd className="m-0 tabular-nums text-ink">{`${call.inputTokens.toLocaleString()} in / ${call.outputTokens.toLocaleString()} out · ${formatUsd(call.costUsd)}`}</dd>
          </div>
          {word && (
            <div>
              <dt className="text-xs font-medium text-ink-muted">Why</dt>
              <dd className="m-0 text-ink">{word.why}</dd>
            </div>
          )}
        </dl>
      )}
      {kidsOpen && children.length > 0 && (
        <ul className="m-0 mb-1 ml-5 flex list-none flex-col gap-1 p-0 pr-1">
          {children.map((c) => (
            <CallLine key={c.call.callId} node={c} stepKey={stepKey} expanded={expanded} onToggle={onToggle} />
          ))}
        </ul>
      )}
    </li>
  );
}
