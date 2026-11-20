/**
 * File: TriggersPanel.test.tsx
 * Component tests for the Triggers panel (moved with it from Studio's drawer to the release page's
 * Triggers tab, previously part of runAndTriggers.test.tsx): the webhook secret is shown once and
 * dropped on dismiss, schedules are validated before any call, triggers enable/disable, and a server
 * refusal is shown. Queue triggers (build-queue-consumer): create with the project's queue picker, the server's
 * concurrency 400 shown, concurrency change, and delete (every type) only after a confirmation. The client is a fake; the HTTP layer is covered by the Registry suites.
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ITriggersClient, TriggerDto } from '@/features/studio/api/triggersClient';
import type { IQueueClient, WorkQueueSummary } from '@/shared/api/IQueueClient';
import { ApiError } from '@/shared/api/errors';
import { TriggersPanel } from './TriggersPanel';
import { AuthContextTestHarness } from '@/features/auth/testHarness';

/** Renders the panel for a user holding the given permission codes. */
function renderPanel(client: ITriggersClient, perms: string[] = [PERMISSIONS.workflowsAuthor], queueClient?: IQueueClient) {
  return render(<AuthContextTestHarness session={null} permissions={perms}><TriggersPanel workflowId="wf" client={client} onClose={() => {}} projectId="p1" queueClient={queueClient} /></AuthContextTestHarness>);
}

describe('TriggersPanel', () => {
  const cron: TriggerDto = { triggerId: 't-cron', workflowId: 'wf', triggerType: 'Cron', isEnabled: true, cronExpression: '*/5 * * * *', nextFireUtc: new Date(Date.now() + 120_000).toISOString(), lastFiredUtc: null };

  /**
   * Builds a fake triggers client over an in-memory list, recording created cron expressions; a created
   * webhook returns a one-time secret like the real server.
   * @param initial Triggers present before the test acts.
   * @returns The fake client plus the list of cron expressions it was asked to create.
   */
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
      createQueue: vi.fn(async (_w, queueId, maxConcurrency) => {
        const t: TriggerDto = { triggerId: 't-q', workflowId: 'wf', triggerType: 'Queue', isEnabled: true, cronExpression: null, nextFireUtc: null, lastFiredUtc: null, queueId, maxConcurrency };
        list = [...list, t];
        return { trigger: t, webhookSecret: null };
      }),
      setMaxConcurrency: vi.fn(async (_w, id, maxConcurrency) => {
        list = list.map((t) => (t.triggerId === id ? { ...t, maxConcurrency } : t));
        return list.find((t) => t.triggerId === id)!;
      }),
      remove: vi.fn(async (_w, id) => {
        list = list.filter((t) => t.triggerId !== id);
      }),
      setEnabled: vi.fn(async (_w, id, enabled) => {
        list = list.map((t) => (t.triggerId === id ? { ...t, isEnabled: enabled } : t));
        return list.find((t) => t.triggerId === id)!;
      }),
    };
  }

  it('lists a schedule with its expression and next fire', async () => {
    renderPanel(fakeTriggers([cron]));
    const row = await screen.findByTestId('trigger-t-cron');
    expect(row.textContent).toMatch(/Every 5 minutes/);
    expect(row.textContent).toMatch(/next in 2 min/);
  });

  it('shows a new webhook secret once and drops it when dismissed', async () => {
    renderPanel(fakeTriggers());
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
    renderPanel(client);
    fireEvent.change(await screen.findByTestId('schedule-custom'), { target: { value: 'every day' } });
    fireEvent.click(screen.getByTestId('add-schedule'));
    expect(screen.getByTestId('cron-error').textContent).toMatch(/5 fields/);
    expect(client.createCron).not.toHaveBeenCalled();
  });

  it('adds a preset schedule and toggles it off and on', async () => {
    const client = fakeTriggers();
    renderPanel(client);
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
    renderPanel(client);
    fireEvent.click(await screen.findByTestId('add-schedule'));
    expect((await screen.findByTestId('triggers-error')).textContent).toMatch(/not a valid/);
  });

  it('is read-only without the workflow-author permission: lists triggers but offers no add or toggle', async () => {
    renderPanel(fakeTriggers([cron]), [PERMISSIONS.workflowsView]);
    await screen.findByTestId('trigger-t-cron');
    expect(screen.getByTestId('triggers-read-only')).toBeTruthy();
    expect(screen.queryByTestId('add-webhook')).toBeNull();
    expect(screen.queryByTestId('add-schedule')).toBeNull();
  });

  const queues: WorkQueueSummary[] = [
    { queueId: 'q-1', name: 'Invoices', projectId: 'p1', maxRetries: 2, createdAt: '2026-11-01T00:00:00Z', newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0 },
  ];
  const fakeQueues = (): IQueueClient => ({ listQueues: vi.fn(async () => queues), createQueue: vi.fn(), listItems: vi.fn(), requeueItem: vi.fn(), addItem: vi.fn() }) as unknown as IQueueClient;
  const queueTrigger: TriggerDto = { triggerId: 't-q', workflowId: 'wf', triggerType: 'Queue', isEnabled: true, cronExpression: null, nextFireUtc: null, lastFiredUtc: null, queueId: 'q-1', maxConcurrency: 2 };

  it('creates a Queue trigger from the project queue picker with the chosen concurrency', async () => {
    const client = fakeTriggers();
    const queueClient = fakeQueues();
    renderPanel(client, [PERMISSIONS.workflowsAuthor], queueClient);
    await waitFor(() => expect(queueClient.listQueues).toHaveBeenCalledWith('p1'));
    await screen.findByRole('option', { name: 'Invoices' });
    fireEvent.change(screen.getByTestId('queue-picker'), { target: { value: 'q-1' } });
    fireEvent.change(screen.getByTestId('queue-concurrency'), { target: { value: '3' } });
    fireEvent.click(screen.getByTestId('add-queue'));
    await waitFor(() => expect(client.createQueue).toHaveBeenCalledWith('wf', 'q-1', 3));
    const row = await screen.findByTestId('trigger-t-q');
    expect(row.textContent).toMatch(/Queue: Invoices/);
    expect(screen.getByTestId('concurrency-t-q').textContent).toBe('3');
  });

  it('asks for a queue before calling the server', async () => {
    const client = fakeTriggers();
    renderPanel(client, [PERMISSIONS.workflowsAuthor], fakeQueues());
    fireEvent.click(await screen.findByTestId('add-queue'));
    expect(screen.getByTestId('queue-form-error').textContent).toMatch(/Pick a queue/);
    expect(client.createQueue).not.toHaveBeenCalled();
  });

  it('shows the server message when the concurrency is above the tenant ceiling', async () => {
    const client = fakeTriggers();
    client.createQueue = vi.fn(async () => {
      throw new ApiError('maxConcurrency cannot be more than 5 for this tenant.', 400, 'validation');
    });
    renderPanel(client, [PERMISSIONS.workflowsAuthor], fakeQueues());
    await screen.findByRole('option', { name: 'Invoices' });
    fireEvent.change(screen.getByTestId('queue-picker'), { target: { value: 'q-1' } });
    fireEvent.change(screen.getByTestId('queue-concurrency'), { target: { value: '50' } });
    fireEvent.click(screen.getByTestId('add-queue'));
    expect((await screen.findByTestId('triggers-error')).textContent).toBe('maxConcurrency cannot be more than 5 for this tenant.');
  });

  it('changes the concurrency of a Queue trigger', async () => {
    const client = fakeTriggers([queueTrigger]);
    renderPanel(client, [PERMISSIONS.workflowsAuthor], fakeQueues());
    fireEvent.change(await screen.findByTestId('concurrency-input-t-q'), { target: { value: '4' } });
    fireEvent.click(screen.getByTestId('save-concurrency-t-q'));
    await waitFor(() => expect(client.setMaxConcurrency).toHaveBeenCalledWith('wf', 't-q', 4));
    await waitFor(() => expect(screen.getByTestId('concurrency-t-q').textContent).toBe('4'));
  });

  it('asks for confirmation before deleting, and deletes only on confirm', async () => {
    const client = fakeTriggers([cron]);
    renderPanel(client);
    fireEvent.click(await screen.findByTestId('delete-t-cron'));
    expect(client.remove).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(client.remove).not.toHaveBeenCalled();
    expect(screen.getByTestId('trigger-t-cron')).toBeTruthy();

    fireEvent.click(screen.getByTestId('delete-t-cron'));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(client.remove).toHaveBeenCalledWith('wf', 't-cron'));
    await waitFor(() => expect(screen.queryByTestId('trigger-t-cron')).toBeNull());
  });

  it('hides Delete and the concurrency editor without the author permission', async () => {
    renderPanel(fakeTriggers([cron, queueTrigger]), [PERMISSIONS.workflowsView], fakeQueues());
    await screen.findByTestId('trigger-t-q');
    expect(screen.queryByTestId('delete-t-cron')).toBeNull();
    expect(screen.queryByTestId('concurrency-input-t-q')).toBeNull();
    expect(screen.queryByTestId('add-queue')).toBeNull();
    expect(screen.getByTestId('concurrency-t-q').textContent).toBe('2');
  });
});
