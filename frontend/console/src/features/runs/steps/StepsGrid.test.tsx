/**
 * File: StepsGrid.test.tsx
 * Tests of the Steps tab body with a faked `IRunStepsClient`: rows render in server order with the column text and chips, filters
 * send their query parameters (debounced search), expand and collapse in place with `aria-expanded`, the agent block with nested tool
 * calls (first 5, Show all N, per-call expansion), Show full fetching the payload route, withheld and masked notices, generic nested
 * children, and the empty and filtered-empty states.
 */
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { useState } from 'react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { IRunStepsClient } from '@/shared/api/IRunStepsClient';
import { StepsGrid } from './StepsGrid';
import { useRunStepsView } from './useRunStepsView';
import { makeAgentItem, makeCall, makeIssue, makeItem, makePage, makeStepsClient } from './stepsFixtures';

/** Hosts the grid the way the page does: the view hook plus a held expansion set. */
function Host({ names }: { names?: ReadonlyMap<string, string> }) {
  const view = useRunStepsView('run-1');
  const [expanded, setExpanded] = useState<ReadonlySet<string>>(new Set());
  return (
    <StepsGrid
      runId="run-1"
      view={view}
      expanded={expanded}
      onToggle={(k) =>
        setExpanded((prev) => {
          const next = new Set(prev);
          if (next.has(k)) next.delete(k);
          else next.add(k);
          return next;
        })
      }
      focus={null}
      names={names}
    />
  );
}

/** Renders the host with a client. */
function show(client: IRunStepsClient, names?: ReadonlyMap<string, string>) {
  return render(
    <ClientProvider clients={{ runStepsClient: client }}>
      <MemoryRouter>
        <Host names={names} />
      </MemoryRouter>
    </ClientProvider>,
  );
}

describe('StepsGrid rows', () => {
  it('renders the rows in server order with kind, outcome chip, result, model and duration', async () => {
    const client = makeStepsClient(
      makePage([
        makeAgentItem(2, { nodeId: 'newest' }),
        makeItem({ nodeId: 'older', outcome: 'Failed', state: 'Failed', hasProblems: true, resultLine: null }),
      ]),
    );
    show(client);
    const rows = await screen.findAllByTestId('step-row');
    expect(rows.map((r) => r.getAttribute('data-step-key'))).toEqual(['newest#1', 'older#1']);
    const first = within(rows[0]);
    expect(first.getByText('Agent (agent.invoke)')).toBeInTheDocument();
    expect(first.getByText('Succeeded')).toBeInTheDocument();
    expect(first.getByText('3 calls · $0.12')).toBeInTheDocument();
    expect(first.getByText('2.0 s')).toBeInTheDocument();
    const second = within(rows[1]);
    expect(second.getByText('Failed')).toBeInTheDocument();
    expect(second.getAllByText('—').length).toBeGreaterThan(0);
  });

  it('adds a red Refused chip for an agent with refused calls and an amber Not saved chip for an artifact issue', async () => {
    const refused = makeAgentItem(1, { nodeId: 'ag', hasProblems: true });
    refused.agent!.refusedToolCalls = 1;
    const notSaved = makeItem({ nodeId: 'shot', hasProblems: true });
    show(makeStepsClient(makePage([refused, notSaved], { issues: [makeIssue({ code: 'ARTIFACT_STORE_NOT_CONFIGURED', nodeId: 'shot', severity: 'Warning' })] })));
    await screen.findAllByTestId('step-row');
    expect(screen.getByText('Refused').getAttribute('data-tone')).toBe('danger');
    expect(screen.getByText('Not saved').getAttribute('data-tone')).toBe('warning');
  });

  it('toggles a row open and closed in place with aria-expanded', async () => {
    show(makeStepsClient());
    const toggle = await screen.findByRole('button', { name: /fetch/ });
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    fireEvent.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByTestId('step-detail-row')).toBeInTheDocument();
    expect(screen.getByText('1 of 3')).toBeInTheDocument();
    expect(screen.getByTestId('step-input-fetch#1-json')).toHaveTextContent('"url": "https://example.test"');
    fireEvent.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByTestId('step-detail-row')).toBeNull();
  });

  it('shows the error with a plain fix from the issue, withheld notices and masked property names', async () => {
    const item = makeItem({
      nodeId: 'bad',
      outcome: 'Failed',
      state: 'Failed',
      hasProblems: true,
      errorCategory: 'Connector',
      errorMessage: 'The service said no.',
      inputWithheld: true,
      input: null,
      withheldProperties: ['apiKey'],
    });
    show(makeStepsClient(makePage([item], { issues: [makeIssue({ nodeId: 'bad', fix: 'Check the connection login.', code: 'CONNECTOR' })] })));
    fireEvent.click(await screen.findByRole('button', { name: /bad/ }));
    expect(screen.getByTestId('step-error')).toHaveTextContent('The service said no.');
    expect(screen.getByTestId('step-fix')).toHaveTextContent('Check the connection login.');
    expect(screen.getByTestId('step-input-bad#1-withheld')).toBeInTheDocument();
    expect(screen.getByTestId('step-withheld-properties')).toHaveTextContent('apiKey');
  });

  it('renders children one indent deeper through the same row', async () => {
    const parent = makeItem({ nodeId: 'parent', children: [makeItem({ nodeId: 'kid' })] });
    show(makeStepsClient(makePage([parent])));
    const rows = await screen.findAllByTestId('step-row');
    expect(rows[1].getAttribute('data-depth')).toBe('1');
  });

  it('shows an empty state, and a clear-filters link when filters hide everything', async () => {
    const client = makeStepsClient(makePage([]));
    show(client);
    expect(await screen.findByTestId('steps-empty')).toHaveTextContent('No steps were recorded');
    fireEvent.change(screen.getByLabelText('Outcome'), { target: { value: 'problems' } });
    expect(await screen.findByRole('button', { name: 'Clear filters' })).toBeInTheDocument();
  });
});

describe('StepsGrid agent rows', () => {
  it('shows agent facts and the first five tool calls, then all on Show all', async () => {
    show(makeStepsClient(makePage([makeAgentItem(8)])));
    fireEvent.click(await screen.findByRole('button', { name: /agent1/ }));
    const agent = screen.getByTestId('step-agent');
    expect(agent).toHaveTextContent('Data Fetcher');
    expect(agent).toHaveTextContent('v2');
    expect(agent).toHaveTextContent('1,200 / 300');
    expect(agent).toHaveTextContent('Iterations');
    expect(screen.getAllByTestId('tool-call')).toHaveLength(5);
    fireEvent.click(screen.getByRole('button', { name: 'Show all 8' }));
    expect(screen.getAllByTestId('tool-call')).toHaveLength(8);
    expect(screen.getAllByTestId('tool-call')[0]).toHaveTextContent('tool-7');
  });

  it('expands a tool call to arguments and result, with the Runner cut note', async () => {
    const item = makeAgentItem(1);
    item.agent!.toolCalls = [makeCall(0, { outcome: 'refused', errorCode: 'POLICY_DENIED', recordedTruncated: true })];
    show(makeStepsClient(makePage([item])));
    fireEvent.click(await screen.findByRole('button', { name: /agent1/ }));
    const call = screen.getByTestId('tool-call');
    expect(call).toHaveTextContent('POLICY_DENIED');
    fireEvent.click(within(call).getAllByRole('button')[0]);
    expect(screen.getByTestId('tool-call-runner-cut')).toHaveTextContent('2,000 characters');
    expect(screen.getByTestId('call-args-agent1#1#tc0-json')).toHaveTextContent('"n": 0');
  });
});

describe('StepsGrid Show full', () => {
  it('fetches the step payload route and replaces the cut text', async () => {
    const client = makeStepsClient(makePage([makeItem({ output: '{"rows":[1,2', outputTruncated: true })]));
    show(client);
    fireEvent.click(await screen.findByRole('button', { name: /fetch/ }));
    fireEvent.click(screen.getByTestId('step-output-fetch#1-full'));
    await waitFor(() => expect(client.getStepPayload).toHaveBeenCalledWith('run-1', 'fetch', 1, 'output', undefined));
    expect(await screen.findByTestId('step-output-fetch#1-json')).toHaveTextContent('"full": true');
    expect(screen.queryByTestId('step-output-fetch#1-full')).toBeNull();
  });

  it('fetches the tool call payload route by recorded index', async () => {
    const item = makeAgentItem(1);
    item.agent!.toolCalls = [makeCall(7, { resultTruncated: true, result: '{"x":' })];
    const client = makeStepsClient(makePage([item]));
    show(client);
    fireEvent.click(await screen.findByRole('button', { name: /agent1/ }));
    fireEvent.click(within(screen.getByTestId('tool-call')).getAllByRole('button')[0]);
    fireEvent.click(screen.getByTestId('call-result-agent1#1#tc7-full'));
    await waitFor(() => expect(client.getToolCallPayload).toHaveBeenCalledWith('run-1', 'agent1', 7, 1, 'result', undefined));
    expect(await screen.findByTestId('call-result-agent1#1#tc7-json')).toHaveTextContent('"fullCall": true');
  });
});

describe('StepsGrid filters', () => {
  it('sends outcome and kind at once and the search text after the debounce', async () => {
    const client = makeStepsClient();
    show(client);
    await screen.findByTestId('step-row');
    fireEvent.change(screen.getByLabelText('Outcome'), { target: { value: 'problems' } });
    await waitFor(() => expect(client.getSteps).toHaveBeenLastCalledWith('run-1', expect.objectContaining({ outcome: 'problems', page: 1 }), expect.anything()));
    fireEvent.change(screen.getByLabelText('Kind'), { target: { value: 'Agent' } });
    await waitFor(() => expect(client.getSteps).toHaveBeenLastCalledWith('run-1', expect.objectContaining({ outcome: 'problems', kind: 'Agent' }), expect.anything()));
    fireEvent.change(screen.getByLabelText('Search'), { target: { value: 'timeout' } });
    expect(client.getSteps).not.toHaveBeenLastCalledWith('run-1', expect.objectContaining({ q: 'timeout' }), expect.anything());
    await waitFor(() => expect(client.getSteps).toHaveBeenLastCalledWith('run-1', expect.objectContaining({ q: 'timeout' }), expect.anything()));
  });

  it('pages with the shared pager', async () => {
    const client = makeStepsClient(makePage([makeItem()], { totalCount: 60 }));
    show(client);
    await screen.findByTestId('step-row');
    fireEvent.click(screen.getByRole('button', { name: /next/i }));
    await waitFor(() => expect(client.getSteps).toHaveBeenLastCalledWith('run-1', expect.objectContaining({ page: 2 }), expect.anything()));
  });
});

describe('StepsGrid revision 1', () => {
  it('shows the name with the id in brackets and a title tooltip, and the type as Label (type)', async () => {
    const names = new Map([['agent1', 'Demo Lab Web Navigator']]);
    show(makeStepsClient(makePage([makeAgentItem(1)])), names);
    const name = await screen.findByTestId('step-name');
    expect(name).toHaveTextContent('Demo Lab Web Navigator (agent1)');
    expect(name.getAttribute('title')).toBe('Demo Lab Web Navigator (agent1)');
    expect(name.className).toContain('truncate');
    expect(name.className).not.toContain('break-all');
    expect(screen.getByTestId('step-type')).toHaveTextContent('Agent (agent.invoke)');
    expect(screen.getByTestId('step-type').getAttribute('title')).toBe('Agent (agent.invoke)');
    fireEvent.click(screen.getByRole('button', { name: /Demo Lab Web Navigator/ }));
    expect(screen.getByTestId('detail-step')).toHaveTextContent('Demo Lab Web Navigator (agent1)');
    expect(screen.getByTestId('detail-type')).toHaveTextContent('Agent (agent.invoke)');
  });

  it('falls back to the id alone when the graph has no name', async () => {
    show(makeStepsClient(makePage([makeItem({ nodeId: 'plain' })])));
    expect(await screen.findByTestId('step-name')).toHaveTextContent(/^plain$/);
  });

  it('labels an End step by its kind when the type is not in the catalogue, and offers End in the Kind filter', async () => {
    show(makeStepsClient(makePage([makeItem({ nodeId: 'finish', nodeType: 'end', kind: 'End' })])));
    expect(await screen.findByTestId('step-type')).toHaveTextContent('End (end)');
    expect(within(screen.getByLabelText('Kind')).getByRole('option', { name: 'End' })).toBeInTheDocument();
  });

  it('puts Not saved only on the step the issue occurrence points at', async () => {
    const agent = makeAgentItem(1, { nodeId: 'agent_1', hasProblems: true });
    const end = makeItem({ nodeId: 'end_1', nodeType: 'terminal', kind: 'End', hasProblems: true });
    const issue = makeIssue({ code: 'ARTIFACT_STORE_NOT_CONFIGURED', nodeId: 'agent_1', severity: 'Warning' });
    show(makeStepsClient(makePage([end, agent], { issues: [issue] })));
    const rows = await screen.findAllByTestId('step-row');
    expect(within(rows[0]).queryByText('Not saved')).toBeNull();
    expect(within(rows[1]).getByText('Not saved')).toBeInTheDocument();
  });

  it('collapses the agent metrics and the tool call list independently', async () => {
    show(makeStepsClient(makePage([makeAgentItem(3)])));
    fireEvent.click(await screen.findByRole('button', { name: /agent1/ }));
    expect(screen.getByTestId('agent-metrics')).toBeInTheDocument();
    expect(screen.getAllByTestId('tool-call')).toHaveLength(3);
    fireEvent.click(screen.getByTestId('agent-metrics-toggle'));
    expect(screen.queryByTestId('agent-metrics')).toBeNull();
    expect(screen.getAllByTestId('tool-call')).toHaveLength(3);
    expect(screen.getByTestId('agent-metrics-toggle').getAttribute('aria-expanded')).toBe('false');
    fireEvent.click(screen.getByTestId('tool-calls-toggle'));
    expect(screen.queryAllByTestId('tool-call')).toHaveLength(0);
    fireEvent.click(screen.getByTestId('tool-calls-toggle'));
    expect(screen.getAllByTestId('tool-call')).toHaveLength(3);
  });
});
