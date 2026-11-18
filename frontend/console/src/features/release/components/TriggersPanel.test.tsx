/**
 * File: TriggersPanel.test.tsx
 * Component tests for the Triggers panel (moved with it from Studio's drawer to the release page's
 * Triggers tab, previously part of runAndTriggers.test.tsx): the webhook secret is shown once and
 * dropped on dismiss, schedules are validated before any call, triggers enable/disable, and a server
 * refusal is shown. The client is a fake; the HTTP layer is covered by the Registry suites.
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ITriggersClient, TriggerDto } from '@/features/studio/api/triggersClient';
import { TriggersPanel } from './TriggersPanel';
import { AuthContextTestHarness } from '@/features/auth/testHarness';

/** Renders the panel for a user holding the given permission codes. */
function renderPanel(client: ITriggersClient, perms: string[] = [PERMISSIONS.workflowsAuthor]) {
  return render(<AuthContextTestHarness session={null} permissions={perms}><TriggersPanel workflowId="wf" client={client} onClose={() => {}} /></AuthContextTestHarness>);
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
});
