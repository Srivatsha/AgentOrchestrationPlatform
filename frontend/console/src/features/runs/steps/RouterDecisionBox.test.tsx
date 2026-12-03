/**
 * File: RouterDecisionBox.test.tsx
 * Proves the run page's "Took: <line>" box for a Router step: a normal choice reads "Took: invoice" with the reason and the other lines (with their descriptions); a fallback reads
 * "Took: other (fallback)" with the plain cause and never the word "fallback" as a reason; needs-review is said in words; the reason is shown as plain text, never as markup; the
 * box sits in the expanded step beside the agent block (tokens and cost); other steps have no box.
 * Steps: render the box alone, then the whole Steps grid with a Router step item.
 */
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { useState } from 'react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { RunStepRouterDto } from '@/shared/api/IRunStepsClient';
import { RouterDecisionBox } from './RouterDecisionBox';
import { StepsGrid } from './StepsGrid';
import { useRunStepsView } from './useRunStepsView';
import { makeAgentItem, makeItem, makePage, makeStepsClient } from './stepsFixtures';

const LINES = [
  { name: 'invoice', description: 'The email is about an invoice', taken: true },
  { name: 'complaint', description: 'The sender is unhappy', taken: false },
  { name: 'other', description: 'Anything else', taken: false },
];
const chosen: RunStepRouterDto = { line: 'invoice', reason: 'It mentions invoice 4471.', fallbackUsed: false, cause: null, fallbackLine: 'other', status: 'succeeded', lines: LINES };
const fellBack: RunStepRouterDto = {
  line: 'other',
  reason: 'fallback',
  fallbackUsed: true,
  cause: 'the model timed out',
  fallbackLine: 'other',
  status: 'fallback',
  lines: [{ name: 'invoice', description: 'The email is about an invoice', taken: false }, { name: 'complaint', description: 'The sender is unhappy', taken: false }, { name: 'other', description: 'Anything else', taken: true }],
};

describe('RouterDecisionBox', () => {
  it('shows the line taken, the reason in plain words and the other lines with their descriptions', () => {
    render(<RouterDecisionBox router={chosen} />);
    expect(screen.getByTestId('router-took')).toHaveTextContent('Took: invoice');
    expect(screen.getByTestId('router-took')).not.toHaveTextContent('(fallback)');
    expect(screen.getByTestId('router-reason')).toHaveTextContent('Why: It mentions invoice 4471.');
    const others = screen.getAllByTestId('router-other-line').map((li) => li.textContent);
    expect(others).toEqual(['complaint: The sender is unhappy', 'other (fallback line): Anything else']);
    expect(screen.queryByTestId('router-cause')).toBeNull();
    expect(screen.queryByText('Fallback')).toBeNull();
  });

  it('a fallback reads "Took: <line> (fallback)" with the cause, and the word fallback is not shown as a reason', () => {
    render(<RouterDecisionBox router={fellBack} />);
    expect(screen.getByTestId('router-took')).toHaveTextContent('Took: other (fallback)');
    expect(screen.getByTestId('router-cause')).toHaveTextContent('The agent could not decide, so the fallback line was taken. Cause: the model timed out.');
    expect(screen.queryByTestId('router-reason')).toBeNull();
    expect(screen.getByText('Fallback').getAttribute('data-tone')).toBe('warning');
  });

  it('says so when the agent chose a line but asked for a review', () => {
    render(<RouterDecisionBox router={{ ...chosen, status: 'needs_review' }} />);
    expect(screen.getByText('Needs review')).toBeInTheDocument();
    expect(screen.getByTestId('router-needs-review')).toHaveTextContent('a person should look at it');
  });

  it('shows the reason as plain text, never as markup', () => {
    const hostile = '<img src=x onerror=alert(1)> <b>bold</b>';
    const { container } = render(<RouterDecisionBox router={{ ...chosen, reason: hostile }} />);
    expect(container.querySelector('img')).toBeNull();
    expect(container.querySelector('b')).toBeNull();
    expect(screen.getByTestId('router-reason')).toHaveTextContent(hostile);
  });

  it('a fallback with no recorded cause still reads sensibly', () => {
    render(<RouterDecisionBox router={{ ...fellBack, cause: null }} />);
    expect(screen.getByTestId('router-cause')).toHaveTextContent('Cause: not recorded.');
  });
});

/** Hosts the grid the way the page does. */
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

describe('Router step in the Steps grid', () => {
  it('shows the box with the agent block (tokens and cost) when the step is opened; other steps have no box', async () => {
    const routerStep = makeAgentItem(0, { nodeId: 'route', nodeType: 'agent.router', router: fellBack, model: { calls: 1, promptTokens: 800, completionTokens: 40, costUsd: 0.02 } });
    const plain = makeItem({ nodeId: 'plain' });
    render(
      <ClientProvider clients={{ runStepsClient: makeStepsClient(makePage([routerStep, plain])) }}>
        <MemoryRouter>
          <Host />
        </MemoryRouter>
      </ClientProvider>,
    );
    fireEvent.click(await screen.findByRole('button', { name: /route/ }));
    const box = screen.getByTestId('router-decision');
    expect(within(box).getByTestId('router-took')).toHaveTextContent('Took: other (fallback)');
    expect(screen.getByTestId('agent-metrics')).toHaveTextContent('800 / 40');
    expect(screen.getByTestId('agent-metrics')).toHaveTextContent('$0.02');
    fireEvent.click(screen.getByRole('button', { name: /plain/ }));
    expect(screen.getAllByTestId('router-decision')).toHaveLength(1);
  });
});
