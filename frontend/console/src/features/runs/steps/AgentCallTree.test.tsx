/**
 * File: AgentCallTree.test.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). Tests the "Called agents" tree of an agent step: nesting by parent (the step's own record is not drawn, an unknown parent attaches at the top,
 * a parent loop cannot hide or hang a call), collapsed by default below the top level, the status chips (tick and "Done" for completed; short words for refusals and failures; the generic
 * "Blocked" and "Failed" for unknown codes), the details (tokens and cost; "Why" only for a refusal or failure; no input, result or turn list), the "More not shown." note, plain-text-only names,
 * no codes or depth numbers on screen, and the step row showing the tree for an agent step and nothing for one without delegates.
 */
import { fireEvent, render, screen, within } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it } from 'vitest';
import type { RunStepTreeCallDto } from '@/shared/api/IRunStepsClient';
import { AgentCallTree, buildCallTree } from './AgentCallTree';
import { callWord } from './agentCallWords';

/** A call with sensible defaults. */
function call(id: string, over: Partial<RunStepTreeCallDto> = {}): RunStepTreeCallDto {
  return { callId: id, parentCallId: null, agentName: `Agent ${id}`, versionNumber: 1, kind: 'Reasoning', depth: 1, state: 'completed', refusalCode: null, inputTokens: 1200, outputTokens: 340, costUsd: 0.0042, durationMs: 2300, ...over };
}

/** Holds the open keys like the page does. */
function Harness({ calls, truncated = false }: { calls: RunStepTreeCallDto[]; truncated?: boolean }) {
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  const toggle = (k: string) =>
    setOpen((s) => {
      const n = new Set(s);
      if (n.has(k)) n.delete(k);
      else n.add(k);
      return n;
    });
  return <AgentCallTree calls={calls} truncated={truncated} stepKey="check#1" expanded={open} onToggle={toggle} />;
}

describe('buildCallTree', () => {
  it('nests by parent, skips the step record, attaches an unknown parent at the top and survives a loop', () => {
    const calls = [
      call('root', { depth: 0 }),
      call('b', { parentCallId: 'root' }),
      call('c', { parentCallId: 'b', depth: 2 }),
      call('orphan', { parentCallId: 'gone' }),
      call('x', { parentCallId: 'y' }),
      call('y', { parentCallId: 'x' }),
    ];
    const tree = buildCallTree(calls);
    expect(tree.map((n) => n.call.callId)).toEqual(['b', 'orphan', 'x', 'y']);
    expect(tree[0].children.map((n) => n.call.callId)).toEqual(['c']);
    expect(buildCallTree([])).toEqual([]);
  });
});

describe('callWord', () => {
  it('maps the known codes to short words and falls back by state', () => {
    expect(callWord('DELEGATE_NOT_READ_ONLY', 'refused').word).toBe('Not allowed');
    expect(callWord('AGENT_KIND_NOT_AVAILABLE', 'refused').word).toBe('Not allowed');
    expect(callWord('DELEGATE_UNVERIFIED', 'refused').word).toBe('Not verified');
    expect(callWord('DELEGATION_CYCLE', 'refused').word).toBe('Loop blocked');
    expect(callWord('DELEGATION_DEPTH', 'refused').word).toBe('Too deep');
    for (const code of ['BUDGET_EXHAUSTED', 'ITERATION_LIMIT', 'CALLEE_ITERATION_LIMIT', 'LLM_BUDGET_EXCEEDED', 'CONTEXT_LIMIT']) expect(callWord(code, 'refused').word).toBe('Limit reached');
    expect(callWord('AGENT_INPUT_MISMATCH', 'refused').word).toBe('Bad input');
    expect(callWord('TIMED_OUT', 'failed').word).toBe('Timed out');
    expect(callWord('BRAND_NEW_CODE', 'refused').word).toBe('Blocked');
    expect(callWord('BRAND_NEW_CODE', 'failed').word).toBe('Failed');
    expect(callWord(null, 'failed').word).toBe('Failed');
  });
});

describe('callWord (round 2 failure codes)', () => {
  it('maps the new callee codes to short words and keeps the old ones', () => {
    const cases: Array<[string, string]> = [
      ['CALLEE_LOGIN_REFUSED', 'Sign-in'],
      ['CALLEE_ITERATION_LIMIT', 'Limit reached'],
      ['AGENT_OUTPUT_MISMATCH', 'Bad answer'],
      ['RESULT_INVALID', 'Bad answer'],
      ['AGENT_REPORTED_FAILED', 'Gave up'],
      ['MODEL_CALL_FAILED', 'Model error'],
      ['TOOL_PLATFORM_FAULT', 'Tool fault'],
      ['NO_RESULT', 'No answer'],
    ];
    for (const [code, word] of cases) expect(callWord(code, 'failed').word).toBe(word);
    expect(callWord('CALLEE_LOGIN_REFUSED', 'failed').why).toBe('The called agent could not sign in to its data source.');
    expect(callWord('NOT_A_KNOWN_CODE', 'failed').word).toBe('Failed');
  });

  it('shows the chip word with the plain explanation as its tooltip, and the generic chip for an unknown code', () => {
    render(<Harness calls={[call('a', { agentName: 'Reader', state: 'failed', refusalCode: 'CALLEE_LOGIN_REFUSED' }), call('b', { agentName: 'Odd', state: 'failed', refusalCode: 'ZZZ' })]} />);
    const chip = (name: string) => within(screen.getAllByTestId('agent-call').find((l) => l.textContent?.includes(name))!).getByTestId('agent-call-status');
    expect(chip('Reader')).toHaveTextContent('Sign-in');
    expect(within(chip('Reader')).getByTitle('The called agent could not sign in to its data source.')).toBeInTheDocument();
    expect(chip('Odd')).toHaveTextContent('Failed');
  });
});

describe('AgentCallTree', () => {
  it('shows the step\'s direct calls and keeps nested calls collapsed until the chevron is pressed', () => {
    render(<Harness calls={[call('b'), call('c', { parentCallId: 'b', depth: 2, agentName: 'Deep one' })]} />);
    const lines = screen.getAllByTestId('agent-call');
    expect(lines).toHaveLength(1);
    expect(screen.queryByText('Deep one')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Show agents called by Agent b' }));
    expect(screen.getByText('Deep one')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Hide agents called by Agent b' }));
    expect(screen.queryByText('Deep one')).not.toBeInTheDocument();
  });

  it('draws name, a small "agent" chip, a tick and Done for a completed call, and the duration', () => {
    render(<Harness calls={[call('b', { durationMs: 2300 })]} />);
    const line = screen.getByTestId('agent-call');
    expect(within(line).getByText('Agent b')).toBeInTheDocument();
    expect(within(line).getByText('agent')).toBeInTheDocument();
    expect(within(line).getByTestId('agent-call-status')).toHaveTextContent('Done');
    expect(within(line).getByText('2.3 s')).toBeInTheDocument();
  });

  it('words refusals and failures shortly, with the generic fallbacks, and never shows a code or a depth', () => {
    render(
      <Harness
        calls={[
          call('a', { agentName: 'Looper', state: 'refused', refusalCode: 'DELEGATION_CYCLE', depth: 3 }),
          call('b', { agentName: 'Slow', state: 'failed', refusalCode: 'TIMED_OUT' }),
          call('c', { agentName: 'Mystery', state: 'refused', refusalCode: 'SOMETHING_NEW' }),
          call('d', { agentName: 'Broken', state: 'failed', refusalCode: 'SOMETHING_ELSE' }),
        ]}
      />,
    );
    const status = (name: string) => within(screen.getAllByTestId('agent-call').find((l) => l.textContent?.includes(name))!).getByTestId('agent-call-status');
    expect(status('Looper')).toHaveTextContent('Loop blocked');
    expect(status('Slow')).toHaveTextContent('Timed out');
    expect(status('Mystery')).toHaveTextContent('Blocked');
    expect(status('Broken')).toHaveTextContent('Failed');
    const text = screen.getByTestId('agent-call-tree').textContent ?? '';
    expect(text).not.toMatch(/DELEGATION_CYCLE|TIMED_OUT|SOMETHING_NEW|SOMETHING_ELSE/);
    expect(text).not.toMatch(/depth|level/i);
  });

  it('opens details on a name: tokens and cost always, Why only for a refusal or failure, and no input, result or turns', () => {
    render(<Harness calls={[call('ok'), call('no', { agentName: 'Looper', state: 'refused', refusalCode: 'DELEGATION_CYCLE', inputTokens: 0, outputTokens: 0, costUsd: 0 })]} />);
    fireEvent.click(screen.getByRole('button', { name: 'Agent ok' }));
    let details = screen.getByTestId('agent-call-details');
    expect(details).toHaveTextContent('Tokens and cost');
    expect(details).toHaveTextContent('1,200 in / 340 out · <$0.01');
    expect(within(details).queryByText('Why')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Looper' }));
    details = screen.getAllByTestId('agent-call-details')[1];
    expect(within(details).getByText('Why')).toBeInTheDocument();
    expect(details).toHaveTextContent('It would have called an agent already in this chain.');
    const all = screen.getByTestId('agent-call-tree').textContent ?? '';
    expect(all).not.toMatch(/Input|Result|Model turns/);
    fireEvent.click(screen.getByRole('button', { name: 'Agent ok' }));
    expect(screen.getAllByTestId('agent-call-details')).toHaveLength(1);
  });

  it('says "More not shown." only when truncated', () => {
    const { rerender } = render(<Harness calls={[call('b')]} truncated />);
    expect(screen.getByTestId('agent-call-tree-truncated')).toHaveTextContent('More not shown.');
    rerender(<Harness calls={[call('b')]} />);
    expect(screen.queryByTestId('agent-call-tree-truncated')).not.toBeInTheDocument();
  });

  it('says "More not shown." even when no call is drawn', () => {
    render(<Harness calls={[call('root', { depth: 0 })]} truncated />);
    expect(screen.getByTestId('agent-call-tree-truncated')).toHaveTextContent('More not shown.');
    expect(screen.queryByTestId('agent-call')).not.toBeInTheDocument();
  });

  it('shows the generic "Unknown" for a state it does not know, never the server word', () => {
    render(<Harness calls={[call('b', { state: 'unknown' }), call('c', { agentName: 'Odd', state: 'weirdstate' })]} />);
    for (const line of screen.getAllByTestId('agent-call')) expect(within(line).getByTestId('agent-call-status')).toHaveTextContent('Unknown');
    expect(screen.getByTestId('agent-call-tree').textContent).not.toMatch(/weirdstate|Weirdstate/);
  });

  it('draws a name as plain text, never as markup', () => {
    render(<Harness calls={[call('b', { agentName: '<img src=x onerror=alert(1)><b>bold</b>' })]} />);
    const tree = screen.getByTestId('agent-call-tree');
    expect(tree.querySelector('img')).toBeNull();
    expect(tree.querySelector('b')).toBeNull();
    expect(tree).toHaveTextContent('<img src=x onerror=alert(1)><b>bold</b>');
  });

  it('draws nothing when there is only the step record', () => {
    render(<Harness calls={[call('root', { depth: 0 })]} />);
    expect(screen.queryByTestId('agent-call-tree')).not.toBeInTheDocument();
  });
});
