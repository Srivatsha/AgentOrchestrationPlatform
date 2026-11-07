/**
 * File: runAndTriggers.test.tsx
 * Component tests for "run from Studio": the Run panel's launch rules (never a draft, point at
 * Promote when nothing is promoted, JSON input validated before any call), its live view (outcome
 * and failure reason, approval wait with SLA, queued-but-unclaimed hint), the polling hook (stops on
 * terminal, stops on unmount), the node run badge, and the Triggers panel (webhook secret shown once
 * and dropped on dismiss, schedule validation, enable/disable). Clients are fakes; the HTTP layer is
 * thin and the real endpoints are covered by the Gateway and Registry suites.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, renderHook, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import type { IVersionsClient, PromotionOverview } from '../../api/versionsClient';
import type { IRunsClient } from '../../api/runsClient';
import type { ITriggersClient, TriggerDto } from '../../api/triggersClient';
import type { RunTimelineDto } from '../../domain/runs/runView';
import { useRunSession } from '../../state/useRunSession';
import { NodeShape } from '../Canvas/NodeShape';
import { TriggersPanel } from '../Triggers/TriggersPanel';
import { RunPanel } from './RunPanel';

const overview = (devVersion: number | null): PromotionOverview => ({
  environments: [
    { environment: 'Dev', versionId: devVersion === null ? null : 'v', versionNumber: devVersion, promotedAtUtc: null, requiresSeparateApprover: false },
    { environment: 'Staging', versionId: null, versionNumber: null, promotedAtUtc: null, requiresSeparateApprover: false },
    { environment: 'Prod', versionId: null, versionNumber: null, promotedAtUtc: null, requiresSeparateApprover: false },
  ],
  history: [],
});

const versionsClientFor = (devVersion: number | null): IVersionsClient =>
  ({ getPromotionOverview: async () => overview(devVersion) }) as unknown as IVersionsClient;

const baseTimeline = (over: Partial<RunTimelineDto>): RunTimelineDto => ({
  runId: 'run-1',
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
  ...over,
});

const idleSession = { phase: 'idle', runId: null, timeline: null, startError: null, pollWarning: null, cancelling: false, cancelError: null } as const;

function renderPanel(opts: { devVersion: number | null; session?: Parameters<typeof RunPanel>[0]['session']; start?: (json: string) => Promise<void>; unsaved?: boolean; onOpenPromote?: () => void; cancel?: () => Promise<void> }) {
  const start = opts.start ?? vi.fn(async () => {});
  render(
    <MemoryRouter>
      <RunPanel
        workflowId="wf-1"
        versionsClient={versionsClientFor(opts.devVersion)}
        session={opts.session ?? idleSession}
        controls={{ start, cancel: opts.cancel ?? vi.fn(async () => {}), clear: vi.fn() }}
        hasUnsavedChanges={opts.unsaved ?? false}
        refreshKey={null}
        onOpenPromote={opts.onOpenPromote ?? (() => {})}
        onClose={() => {}}
        onSelectNode={() => {}}
      />
    </MemoryRouter>,
  );
  return { start };
}

describe('RunPanel launcher', () => {
  it('with nothing promoted, says so, offers Promote, and offers no way to run a draft', async () => {
    const onOpenPromote = vi.fn();
    renderPanel({ devVersion: null, onOpenPromote });

    const notice = await screen.findByTestId('run-not-promoted');
    expect(notice.textContent).toMatch(/Nothing is promoted to Dev/);
    expect(screen.queryByTestId('run-start')).toBeNull();
    fireEvent.click(screen.getByTestId('run-open-promote'));
    expect(onOpenPromote).toHaveBeenCalled();
  });

  it('runs the promoted version with the entered JSON input', async () => {
    const { start } = renderPanel({ devVersion: 4 });
    const input = await screen.findByTestId('run-input');
    fireEvent.change(input, { target: { value: '{"customer":"acme"}' } });
    fireEvent.click(screen.getByTestId('run-start'));
    expect(start).toHaveBeenCalledWith('{"customer":"acme"}');
    expect(screen.getByTestId('run-start').textContent).toMatch(/version 4/);
  });

  it('rejects invalid JSON input without starting anything', async () => {
    const { start } = renderPanel({ devVersion: 4 });
    fireEvent.change(await screen.findByTestId('run-input'), { target: { value: '{"a":' } });
    fireEvent.click(screen.getByTestId('run-start'));
    expect(screen.getByTestId('run-input-error').textContent).toMatch(/valid JSON/);
    expect(start).not.toHaveBeenCalled();
  });

  it('warns that unsaved canvas edits are not part of the promoted version', async () => {
    renderPanel({ devVersion: 2, unsaved: true });
    expect((await screen.findByTestId('run-unsaved-warning')).textContent).toMatch(/not in version 2/);
  });

  it('shows why a start failed', async () => {
    renderPanel({ devVersion: 2, session: { ...idleSession, startError: 'Too many active runs.' } });
    expect((await screen.findByTestId('run-start-error')).textContent).toBe('Too many active runs.');
  });
});

describe('RunPanel live view', () => {
  const watching = (timeline: RunTimelineDto) => ({ phase: timeline.isTerminal ? 'finished' : 'watching', runId: 'run-1', timeline, startError: null, pollWarning: null, cancelling: false, cancelError: null }) as const;

  it('shows a failed run with its reason and the failing node', async () => {
    renderPanel({
      devVersion: 1,
      session: watching(
        baseTimeline({
          status: 'Completed',
          isTerminal: true,
          outcome: 'Failed',
          outcomeSummary: 'HTTP 503 from upstream',
          completedAt: new Date().toISOString(),
          nodes: [
            { nodeId: 'call', nodeType: 'toolkit.http', visit: 1, state: 'Failed', startedAt: new Date(Date.now() - 3000).toISOString(), completedAt: new Date().toISOString(), summary: null, errorCategory: 'ToolFailure', errorMessage: 'HTTP 503 from upstream' },
          ],
        }),
      ),
    });
    expect((await screen.findByTestId('run-failure-reason')).textContent).toMatch(/This run failed\. HTTP 503 from upstream/);
    expect(screen.getByTestId('run-outcome').textContent).toBe('Failed');
    expect(screen.getByTestId('run-step-call').textContent).toMatch(/ToolFailure/);
  });

  it('reads a run paused on approval as waiting on a person, with assignee and SLA', async () => {
    renderPanel({
      devVersion: 1,
      session: watching(
        baseTimeline({
          nodes: [{ nodeId: 'gate', nodeType: 'approval.human', visit: 1, state: 'WaitingOnApproval', startedAt: new Date().toISOString(), completedAt: null, summary: null, errorCategory: null, errorMessage: null }],
          approval: {
            approvalTaskId: 't',
            nodeId: 'gate',
            assigneeRule: 'role:Approver',
            createdAt: new Date().toISOString(),
            slaDeadline: new Date(Date.now() + 3 * 3_600_000).toISOString(),
            slaBreached: false,
          },
        }),
      ),
    });
    const banner = await screen.findByTestId('run-waiting-approval');
    expect(banner.textContent).toMatch(/waiting on role:Approver/);
    expect(banner.textContent).toMatch(/SLA due in 3 h/);
  });

  it('flags an overdue SLA', async () => {
    renderPanel({
      devVersion: 1,
      session: watching(
        baseTimeline({
          nodes: [{ nodeId: 'gate', nodeType: 'approval.human', visit: 1, state: 'WaitingOnApproval', startedAt: new Date().toISOString(), completedAt: null, summary: null, errorCategory: null, errorMessage: null }],
          approval: { approvalTaskId: 't', nodeId: 'gate', assigneeRule: 'role:Approver', createdAt: new Date().toISOString(), slaDeadline: new Date(Date.now() - 600_000).toISOString(), slaBreached: true },
        }),
      ),
    });
    expect((await screen.findByTestId('run-waiting-approval')).textContent).toMatch(/overdue by 10 min/);
  });

  it('says a run is queued when the engine has no history, instead of inventing node states', async () => {
    renderPanel({ devVersion: 1, session: watching(baseTimeline({ historyAvailable: false, status: 'Queued' })) });
    expect((await screen.findByTestId('run-no-history')).textContent).toMatch(/has not picked this run up/);
    expect(screen.queryByTestId('run-timeline')).toBeNull();
  });
});

describe('useRunSession', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  function fakeClient(timelines: RunTimelineDto[]): IRunsClient & { getTimeline: ReturnType<typeof vi.fn> } {
    let i = 0;
    return {
      startRun: vi.fn(async () => ({ runId: 'run-1' })),
      getTimeline: vi.fn(async () => timelines[Math.min(i++, timelines.length - 1)]),
      cancelRun: vi.fn(async () => {}),
      rerun: vi.fn(async () => ({ runId: 'run-2' })),
    };
  }

  it('polls until the run is terminal and then stops', async () => {
    const client = fakeClient([baseTimeline({}), baseTimeline({}), baseTimeline({ isTerminal: true, status: 'Completed', outcome: 'Succeeded' })]);
    const { result } = renderHook(() => useRunSession(client, 'wf'));

    await act(async () => {
      await result.current[1].start('{}');
    });
    expect(result.current[0].phase).toBe('watching');
    for (let n = 0; n < 4; n += 1) {
      await act(async () => {
        await vi.advanceTimersByTimeAsync(1600);
      });
    }
    expect(result.current[0].phase).toBe('finished');
    const calls = client.getTimeline.mock.calls.length;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(20_000);
    });
    expect(client.getTimeline.mock.calls.length).toBe(calls);
  });

  it('stops polling when unmounted', async () => {
    const client = fakeClient([baseTimeline({})]);
    const { result, unmount } = renderHook(() => useRunSession(client, 'wf'));
    await act(async () => {
      await result.current[1].start('{}');
    });
    unmount();
    const calls = client.getTimeline.mock.calls.length;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(20_000);
    });
    expect(client.getTimeline.mock.calls.length).toBe(calls);
  });

  it('reports a start failure and never polls', async () => {
    const client = fakeClient([baseTimeline({})]);
    client.startRun = vi.fn(async () => {
      throw new Error('No version of this workflow is promoted.');
    });
    const { result } = renderHook(() => useRunSession(client, 'wf'));
    await act(async () => {
      await result.current[1].start('{}');
    });
    expect(result.current[0].startError).toMatch(/promoted/);
    expect(client.getTimeline).not.toHaveBeenCalled();
  });
});

describe('useRunSession cancel', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it('asks the Gateway to cancel, re-reads the run at once, and keeps following until it is final', async () => {
    const timelines = [baseTimeline({}), baseTimeline({ cancellationRequested: true }), baseTimeline({ isTerminal: true, status: 'Cancelled', outcome: 'Cancelled' })];
    let i = 0;
    const client = {
      startRun: vi.fn(async () => ({ runId: 'run-1' })),
      getTimeline: vi.fn(async () => timelines[Math.min(i++, timelines.length - 1)]),
      cancelRun: vi.fn(async () => {}),
      rerun: vi.fn(async () => ({ runId: 'run-2' })),
    } satisfies IRunsClient;
    const { result } = renderHook(() => useRunSession(client, 'wf'));
    await act(async () => {
      await result.current[1].start('{}');
    });
    await act(async () => {
      await result.current[1].cancel();
    });
    expect(client.cancelRun).toHaveBeenCalledWith('run-1');
    expect(result.current[0].timeline?.cancellationRequested).toBe(true);
    expect(result.current[0].phase).toBe('watching');
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1600);
    });
    expect(result.current[0].phase).toBe('finished');
  });

  it('shows why a cancel was refused', async () => {
    const client = {
      startRun: vi.fn(async () => ({ runId: 'run-1' })),
      getTimeline: vi.fn(async () => baseTimeline({})),
      cancelRun: vi.fn(async () => {
        throw new Error('Run already finished.');
      }),
      rerun: vi.fn(),
    } satisfies IRunsClient;
    const { result } = renderHook(() => useRunSession(client, 'wf'));
    await act(async () => {
      await result.current[1].start('{}');
    });
    await act(async () => {
      await result.current[1].cancel();
    });
    expect(result.current[0].cancelError).toBe('Run already finished.');
  });
});

describe('RunPanel cancel', () => {
  const live = (over: Partial<RunTimelineDto>) => ({ phase: 'watching', runId: 'run-1', timeline: baseTimeline(over), startError: null, pollWarning: null, cancelling: false, cancelError: null }) as const;

  it('offers Cancel on a running run, and calls it', async () => {
    const cancel = vi.fn(async () => {});
    renderPanel({ devVersion: 1, session: live({}), cancel });
    fireEvent.click(await screen.findByTestId('run-cancel'));
    expect(cancel).toHaveBeenCalled();
  });

  it('shows "Cancellation requested" as a fact and no second Cancel button', async () => {
    renderPanel({ devVersion: 1, session: live({ cancellationRequested: true }) });
    expect((await screen.findByTestId('run-cancellation-requested')).textContent).toBe('Cancellation requested');
    expect(screen.queryByTestId('run-cancel')).toBeNull();
    expect(screen.queryByText(/cancelling/i)).toBeNull();
  });

  it('does not offer Cancel once the run is final', async () => {
    renderPanel({ devVersion: 1, session: { ...live({ isTerminal: true, status: 'Completed', outcome: 'Succeeded' }), phase: 'finished' } });
    await screen.findByTestId('run-live');
    expect(screen.queryByTestId('run-cancel')).toBeNull();
  });
});

describe('NodeShape run badge', () => {
  const baseProps = {
    node: { nodeId: 'n1', nodeType: 'toolkit.http', properties: {} },
    definition: undefined,
    position: { x: 0, y: 0 },
    isStart: false,
    isSelected: false,
    hasBlockingIssue: false,
    onSelect: () => {},
    direction: 'horizontal' as const,
    isConnectTarget: false,
    onDragStart: () => {},
    onDragEnd: () => {},
    onConnectStart: () => {},
    onRequestAddNext: () => {},
    onPositionChange: () => {},
  };

  it('draws nothing without a run status', () => {
    render(<svg><NodeShape {...baseProps} /></svg>);
    expect(screen.queryByTestId('node-run-n1')).toBeNull();
  });

  it.each(['running', 'succeeded', 'failed', 'waiting-approval', 'waiting'] as const)('draws a %s badge and announces it', (visual) => {
    render(<svg><NodeShape {...baseProps} runVisual={visual} /></svg>);
    expect(screen.getByTestId('node-run-n1').getAttribute('data-run-visual')).toBe(visual);
    expect(screen.getByTestId('node-n1').getAttribute('aria-label')).toMatch(/run status/);
  });

  it('labels an approval wait on the canvas', () => {
    render(<svg><NodeShape {...baseProps} runVisual="waiting-approval" /></svg>);
    expect(screen.getByText('Waiting for approval')).toBeTruthy();
  });
});

describe('TriggersPanel', () => {
  const cron: TriggerDto = { triggerId: 't-cron', workflowId: 'wf', triggerType: 'Cron', isEnabled: true, cronExpression: '*/5 * * * *', nextFireUtc: new Date(Date.now() + 120_000).toISOString(), lastFiredUtc: null };

  function fakeTriggers(initial: TriggerDto[] = []): ITriggersClient & { created: string[] } {
    let list = [...initial];
    const created: string[] = [];
    return {
      created,
      list: vi.fn(async () => list),
      createCron: vi.fn(async (_w, expr) => {
        created.push(expr);
        const t: TriggerDto = { ...cron, triggerId: `t-${list.length + 1}`, cronExpression: expr };
        list = [...list, t];
        return { trigger: t, webhookSecret: null };
      }),
      createWebhook: vi.fn(async () => {
        const t: TriggerDto = { triggerId: 't-hook', workflowId: 'wf', triggerType: 'Webhook', isEnabled: true, cronExpression: null, nextFireUtc: null, lastFiredUtc: null };
        list = [...list, t];
        return { trigger: t, webhookSecret: 'ONE-TIME-SECRET' };
      }),
      setEnabled: vi.fn(async (_w, id, enabled) => {
        list = list.map((t) => (t.triggerId === id ? { ...t, isEnabled: enabled } : t));
        return list.find((t) => t.triggerId === id)!;
      }),
    };
  }

  it('lists a schedule with its expression and next fire', async () => {
    render(<TriggersPanel workflowId="wf" client={fakeTriggers([cron])} onClose={() => {}} />);
    const row = await screen.findByTestId('trigger-t-cron');
    expect(row.textContent).toMatch(/Every 5 minutes/);
    expect(row.textContent).toMatch(/next in 2 min/);
  });

  it('shows a new webhook secret once and drops it when dismissed', async () => {
    render(<TriggersPanel workflowId="wf" client={fakeTriggers()} onClose={() => {}} />);
    fireEvent.click(await screen.findByTestId('add-webhook'));
    expect((await screen.findByTestId('webhook-secret-value')).textContent).toBe('ONE-TIME-SECRET');
    expect(screen.getByTestId('webhook-secret-box').textContent).toMatch(/cannot be shown again/);
    // The URL is shown, the secret is not part of it.
    expect(screen.getByTestId('trigger-t-hook').textContent).toMatch(/\/api\/v1\/triggers\/t-hook\/webhook/);
    expect(screen.getByTestId('trigger-t-hook').textContent).not.toMatch(/ONE-TIME-SECRET/);

    fireEvent.click(screen.getByTestId('webhook-secret-dismiss'));
    await waitFor(() => expect(screen.queryByTestId('webhook-secret-value')).toBeNull());
    expect(document.body.textContent).not.toMatch(/ONE-TIME-SECRET/);
  });

  it('rejects a malformed cron expression before calling the server', async () => {
    const client = fakeTriggers();
    render(<TriggersPanel workflowId="wf" client={client} onClose={() => {}} />);
    fireEvent.change(await screen.findByTestId('schedule-custom'), { target: { value: 'every day' } });
    fireEvent.click(screen.getByTestId('add-schedule'));
    expect(screen.getByTestId('cron-error').textContent).toMatch(/5 fields/);
    expect(client.createCron).not.toHaveBeenCalled();
  });

  it('adds a preset schedule and toggles it off and on', async () => {
    const client = fakeTriggers();
    render(<TriggersPanel workflowId="wf" client={client} onClose={() => {}} />);
    fireEvent.click(await screen.findByTestId('add-schedule'));
    const toggle = await screen.findByTestId('toggle-t-1');
    expect(toggle.textContent).toMatch(/Enabled/);
    fireEvent.click(toggle);
    await waitFor(() => expect(screen.getByTestId('toggle-t-1').textContent).toMatch(/Disabled/));
    expect(client.setEnabled).toHaveBeenCalledWith('wf', 't-1', false);
  });

  it('shows a server refusal such as a bad expression', async () => {
    const client = fakeTriggers();
    client.createCron = vi.fn(async () => {
      throw new Error("'61 * * * *' is not a valid 5-field cron expression");
    });
    render(<TriggersPanel workflowId="wf" client={client} onClose={() => {}} />);
    fireEvent.click(await screen.findByTestId('add-schedule'));
    expect((await screen.findByTestId('triggers-error')).textContent).toMatch(/not a valid/);
  });
});
