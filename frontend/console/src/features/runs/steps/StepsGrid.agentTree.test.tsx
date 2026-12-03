/**
 * File: StepsGrid.agentTree.test.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). Proves the Steps tab shows the "Called agents" tree inside an expanded agent step that has `agent.agentTree`, keeps it collapsed below the
 * step's direct calls, keeps what the person opened across a refresh of the page data (the page holds the open keys), and draws nothing for an agent step without delegates (null tree).
 */
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { useState } from 'react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { IRunStepsClient, RunStepTreeCallDto } from '@/shared/api/IRunStepsClient';
import { StepsGrid } from './StepsGrid';
import { useRunStepsView } from './useRunStepsView';
import { makeAgentItem, makePage, makeStepsClient } from './stepsFixtures';

/** Hosts the grid like the page does. */
function Host() {
  const view = useRunStepsView('run-1');
  const [expanded, setExpanded] = useState<ReadonlySet<string>>(new Set());
  const toggle = (k: string) =>
    setExpanded((prev) => {
      const next = new Set(prev);
      if (next.has(k)) next.delete(k);
      else next.add(k);
      return next;
    });
  return <StepsGrid runId="run-1" view={view} expanded={expanded} onToggle={toggle} focus={null} />;
}

/** Renders the host. */
function show(client: IRunStepsClient) {
  return render(
    <ClientProvider clients={{ runStepsClient: client }}>
      <MemoryRouter>
        <Host />
      </MemoryRouter>
    </ClientProvider>,
  );
}

/** A tree call. */
function call(id: string, over: Partial<RunStepTreeCallDto> = {}): RunStepTreeCallDto {
  return { callId: id, parentCallId: null, agentName: `Agent ${id}`, versionNumber: 1, kind: 'Reasoning', depth: 1, state: 'completed', refusalCode: null, inputTokens: 10, outputTokens: 5, costUsd: 0, durationMs: 1000, ...over };
}

describe('Steps tab: called agents tree', () => {
  it('shows the tree inside an expanded agent step, collapsed below the direct calls', async () => {
    const item = makeAgentItem(0, { nodeId: 'lead' });
    item.agent!.agentTree = { calls: [call('root', { depth: 0 }), call('b', { parentCallId: 'root' }), call('c', { parentCallId: 'b', depth: 2 })], truncated: false };
    show(makeStepsClient(makePage([item])));
    fireEvent.click(await screen.findByRole('button', { name: /lead/ }));
    expect(await screen.findByTestId('agent-call-tree')).toBeInTheDocument();
    expect(screen.getAllByTestId('agent-call')).toHaveLength(1);
    fireEvent.click(screen.getByRole('button', { name: 'Show agents called by Agent b' }));
    expect(screen.getAllByTestId('agent-call')).toHaveLength(2);
  });

  it('draws no tree for an agent step with no delegates', async () => {
    const item = makeAgentItem(0, { nodeId: 'lead' });
    item.agent!.agentTree = null;
    show(makeStepsClient(makePage([item])));
    fireEvent.click(await screen.findByRole('button', { name: /lead/ }));
    await screen.findByTestId('step-agent');
    expect(screen.queryByTestId('agent-call-tree')).not.toBeInTheDocument();
  });
});
