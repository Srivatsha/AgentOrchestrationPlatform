// File: TriggersPanel.tsx
// The Triggers tab of the workflow release page (moved here from Studio's bottom drawer): list a workflow's triggers, add a
// schedule or a webhook, and turn each on or off. Both kinds start the version PROMOTED to the
// served environment with an empty input - never the draft - which the panel says up front.
//
// Webhook secret handling: the Registry generates the secret and returns it exactly once, in the
// create response. It is held only in this component's state, shown in a dismissible box with a copy
// button and a plain "cannot be shown again" warning, and dropped on dismiss, on workflow change
// and on unmount. It is never written to storage, the URL, or a log.
// Updated 2026-11-08 (build-console-design-system): buttons are the shared Button and the add-trigger row is a shared Toolbar.
// Updated 2026-11-20 (build-queue-consumer): a Queue trigger type (queue picker over the workflow's project queues and a
// max-concurrency field; the server's 400 above the tenant ceiling is shown as is), a concurrency editor on Queue rows, and
// a Delete on every trigger row behind a confirmation dialog (destructive actions always ask).

import { useCallback, useEffect, useState } from 'react';
import { ApiError } from '@/shared/api/errors';
import { useCanDo } from '@/features/auth/permissionMatrix';
import type { ITriggersClient, TriggerDto } from '@/features/studio/api/triggersClient';
import { RUN_ENVIRONMENT } from '@/features/studio/domain/runs/runView';
import { SCHEDULE_PRESETS, cronShapeError, describeCron, relativeTime, webhookCurl, webhookUrl } from '@/features/studio/domain/runs/triggerFormat';
import { Button, Toolbar } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import type { IQueueClient, WorkQueueSummary } from '@/shared/api/IQueueClient';

/** Props for {@link TriggersPanel}. */
export interface TriggersPanelProps {
  readonly workflowId: string;
  readonly client: ITriggersClient;
  /** Shows a Close link when given (a drawer host); the release page's tab passes none. */
  readonly onClose?: () => void;
  /** The workflow's project; Queue triggers can only name a queue of this project. Null or absent: no project queues to offer. */
  readonly projectId?: string | null;
  /** Lists the project's queues for the Queue picker and names. Without it the Queue type is not offered. */
  readonly queueClient?: IQueueClient;
}

/** A just-created webhook whose secret is on screen. */
interface RevealedSecret {
  readonly triggerId: string;
  readonly secret: string;
}

/** Manage triggers for the open workflow. */
export function TriggersPanel({ workflowId, client, onClose, projectId = null, queueClient }: TriggersPanelProps) {
  // Adding and toggling triggers need the workflow-author permission (UX only; the Registry re-checks every call).
  const canAuthor = useCanDo('trigger.manage');
  const [triggers, setTriggers] = useState<TriggerDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [revealed, setRevealed] = useState<RevealedSecret | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const [preset, setPreset] = useState(SCHEDULE_PRESETS[1].cron);
  const [custom, setCustom] = useState('');
  const [cronError, setCronError] = useState<string | null>(null);
  const [nowMs, setNowMs] = useState(() => Date.now());
  const [queues, setQueues] = useState<WorkQueueSummary[]>([]);
  const [queueId, setQueueId] = useState('');
  const [concurrency, setConcurrency] = useState('1');
  const [concurrencyError, setConcurrencyError] = useState<string | null>(null);
  /** Pending concurrency edits on Queue rows, by trigger id (absent = unchanged). */
  const [edits, setEdits] = useState<Record<string, string>>({});
  const [deleting, setDeleting] = useState<TriggerDto | null>(null);

  const load = useCallback(async () => {
    if (!workflowId) return;
    try {
      setTriggers(await client.list(workflowId));
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not load triggers.');
    }
  }, [client, workflowId]);

  useEffect(() => {
    setTriggers(null);
    setRevealed(null);
    setCopied(null);
    void load();
  }, [load]);

  // The project's queues feed the picker and name the Queue rows. A failure leaves the list empty (the picker says so).
  useEffect(() => {
    setQueues([]);
    setQueueId('');
    if (!queueClient || !projectId) return;
    let cancelled = false;
    queueClient
      .listQueues(projectId)
      .then((list) => {
        if (!cancelled) setQueues(list);
      })
      .catch(() => {
        if (!cancelled) setQueues([]);
      });
    return () => {
      cancelled = true;
    };
  }, [queueClient, projectId]);

  // Keep "next fire" / "last fired" honest while the panel stays open.
  useEffect(() => {
    const id = window.setInterval(() => {
      setNowMs(Date.now());
      void load();
    }, 15_000);
    return () => window.clearInterval(id);
  }, [load]);

  /** Runs one trigger action and reloads the list, keeping a failure on screen. */
  async function run(action: () => Promise<void>): Promise<void> {
    setBusy(true);
    setError(null);
    try {
      await action();
    } catch (err) {
      setError(err instanceof ApiError || err instanceof Error ? err.message : 'That did not work.');
    } finally {
      setBusy(false);
    }
  }

  /** Adds a cron trigger. The server validates the expression, so a bad one comes back as a readable error. */
  async function addSchedule(): Promise<void> {
    const expr = (custom.trim() || preset).trim();
    const shape = cronShapeError(expr);
    if (shape) {
      setCronError(shape);
      return;
    }
    setCronError(null);
    await run(async () => {
      await client.createCron(workflowId, expr);
      await load();
    });
  }

  /** Adds a webhook trigger and reveals its secret, which is shown only this once. */
  async function addWebhook(): Promise<void> {
    await run(async () => {
      const created = await client.createWebhook(workflowId);
      if (created.webhookSecret) setRevealed({ triggerId: created.trigger.triggerId, secret: created.webhookSecret });
      await load();
    });
  }

  /** Parses a concurrency field: a whole number of at least 1, or null when it is not. */
  function parseConcurrency(text: string): number | null {
    const n = Number(text);
    return Number.isInteger(n) && n >= 1 ? n : null;
  }

  /**
   * Adds a Queue trigger. The server re-checks the queue (404 when missing or not in this project) and caps the
   * concurrency at the tenant ceiling (400 with its own message, shown in the panel's error line).
   */
  async function addQueue(): Promise<void> {
    const n = parseConcurrency(concurrency);
    if (!queueId) {
      setConcurrencyError('Pick a queue first.');
      return;
    }
    if (n === null) {
      setConcurrencyError('Max concurrency must be a whole number of at least 1.');
      return;
    }
    setConcurrencyError(null);
    await run(async () => {
      await client.createQueue(workflowId, queueId, n);
      setQueueId('');
      setConcurrency('1');
      await load();
    });
  }

  /** Saves a changed concurrency limit on a Queue trigger. */
  async function saveConcurrency(t: TriggerDto): Promise<void> {
    const n = parseConcurrency(edits[t.triggerId] ?? '');
    if (n === null) {
      setError('Max concurrency must be a whole number of at least 1.');
      return;
    }
    await run(async () => {
      await client.setMaxConcurrency(workflowId, t.triggerId, n);
      setEdits(({ [t.triggerId]: _dropped, ...rest }) => rest);
      await load();
    });
  }

  /** Deletes the trigger the confirmation dialog is open for, then closes it. A failure stays on screen. */
  async function confirmDelete(): Promise<void> {
    const t = deleting;
    if (!t) return;
    await run(async () => {
      await client.remove(workflowId, t.triggerId);
      await load();
    });
    setDeleting(null);
  }

  /** The display name of a queue id, falling back to the id when the queue is not in the loaded list. */
  function queueName(id: string | null | undefined): string {
    return queues.find((q) => q.queueId === id)?.name ?? id ?? 'unknown queue';
  }

  /** Enables or disables a trigger. */
  async function toggle(t: TriggerDto): Promise<void> {
    await run(async () => {
      await client.setEnabled(workflowId, t.triggerId, !t.isEnabled);
      await load();
    });
  }

  /** Copies a webhook URL or secret, showing a brief confirmation. */
  async function copy(label: string, text: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(text);
      setCopied(label);
      window.setTimeout(() => setCopied((c) => (c === label ? null : c)), 2000);
    } catch {
      setCopied(null);
      setError('Could not copy automatically - select the text and copy it by hand.');
    }
  }

  return (
    <section className="rounded-md border border-line bg-surface-2 p-3" aria-label="Triggers" data-testid="triggers-panel">
      <div className="mb-3 flex items-center gap-2">
        <h2 className="text-sm font-semibold text-ink">Triggers</h2>
        <span className="text-xs text-ink-muted">
          Each firing runs the version promoted to {RUN_ENVIRONMENT}. Schedules and webhooks run with an empty input (a webhook&apos;s request body is not passed to the run); a queue trigger starts one run per queue item, with the item as input.
        </span>
        <div className="flex-1" />
        {onClose && (
          <Button variant="ghost" size="sm" onClick={onClose} aria-label="Close triggers panel">
            Close
          </Button>
        )}
      </div>

      {!workflowId ? (
        <p className="text-xs text-ink-muted">Open a workflow to manage its triggers.</p>
      ) : (
        <div className="flex flex-col gap-3">
          {error && (
            <p className="text-xs text-danger" role="alert" data-testid="triggers-error">
              {error}
            </p>
          )}

          {revealed && (
            <div className="rounded-md border border-warning bg-warning-tint p-3" role="alert" data-testid="webhook-secret-box">
              <p className="text-sm font-medium text-ink">Copy this webhook secret now. It cannot be shown again.</p>
              <p className="mt-1 text-xs text-ink-soft">Only a hash is stored. If you lose it, create a new webhook trigger and disable this one.</p>
              <div className="mt-2 flex items-center gap-2">
                <code className="min-w-0 flex-1 break-all rounded-sm border border-border bg-surface px-2 py-1 font-mono text-xs text-ink" data-testid="webhook-secret-value">
                  {revealed.secret}
                </code>
                <Button size="sm" onClick={() => void copy('secret', revealed.secret)}>
                  {copied === 'secret' ? 'Copied' : 'Copy secret'}
                </Button>
              </div>
              <Button variant="primary" size="sm" className="mt-2" onClick={() => setRevealed(null)} data-testid="webhook-secret-dismiss">
                I have saved it
              </Button>
            </div>
          )}

          {!canAuthor && (
            <p className="text-xs text-ink-muted" data-testid="triggers-read-only">
              Read-only: your personas do not allow changing triggers. You can see what is configured.
            </p>
          )}

          {canAuthor && (
          <div className="rounded-md border border-line bg-surface p-3">
            <p className="mb-2 text-xs font-medium text-ink">Add a trigger</p>
            <Toolbar label="Add trigger" className="items-end gap-3">
              <div className="flex flex-col gap-1">
                <label htmlFor="schedule-preset" className="text-xs text-ink-soft">
                  Schedule (UTC)
                </label>
                <div className="flex items-center gap-2">
                  <select
                    id="schedule-preset"
                    value={preset}
                    onChange={(e) => setPreset(e.target.value)}
                    className="rounded-sm border border-border bg-surface px-2 py-1 text-xs text-ink"
                    data-testid="schedule-preset"
                  >
                    {SCHEDULE_PRESETS.map((p) => (
                      <option key={p.cron} value={p.cron}>
                        {p.label}
                      </option>
                    ))}
                  </select>
                  <input
                    value={custom}
                    onChange={(e) => {
                      setCustom(e.target.value);
                      setCronError(null);
                    }}
                    placeholder="or custom: 0 9 * * 1-5"
                    aria-label="Custom cron expression"
                    className="w-44 rounded-sm border border-border bg-surface px-2 py-1 font-mono text-xs text-ink"
                    data-testid="schedule-custom"
                  />
                  <Button variant="primary" size="sm" onClick={() => void addSchedule()} disabled={busy} data-testid="add-schedule">
                    Add schedule
                  </Button>
                </div>
                {cronError && (
                  <p className="text-xs text-danger" role="alert" data-testid="cron-error">
                    {cronError}
                  </p>
                )}
              </div>
              <Button size="sm" onClick={() => void addWebhook()} disabled={busy} data-testid="add-webhook">
                Add webhook
              </Button>
              {queueClient && (
                <div className="flex flex-col gap-1" data-testid="queue-trigger-form">
                  <label htmlFor="queue-trigger-queue" className="text-xs text-ink-soft">
                    Queue
                  </label>
                  <div className="flex items-center gap-2">
                    <select
                      id="queue-trigger-queue"
                      value={queueId}
                      onChange={(e) => {
                        setQueueId(e.target.value);
                        setConcurrencyError(null);
                      }}
                      className="rounded-sm border border-border bg-surface px-2 py-1 text-xs text-ink"
                      data-testid="queue-picker"
                    >
                      <option value="">{queues.length === 0 ? 'No queues in this project' : 'Pick a queue'}</option>
                      {queues.map((q) => (
                        <option key={q.queueId} value={q.queueId}>
                          {q.name}
                        </option>
                      ))}
                    </select>
                    <label htmlFor="queue-trigger-concurrency" className="text-xs text-ink-soft">
                      Max concurrency
                    </label>
                    <input
                      id="queue-trigger-concurrency"
                      type="number"
                      min={1}
                      value={concurrency}
                      onChange={(e) => {
                        setConcurrency(e.target.value);
                        setConcurrencyError(null);
                      }}
                      className="w-16 rounded-sm border border-border bg-surface px-2 py-1 text-xs text-ink"
                      data-testid="queue-concurrency"
                    />
                    <Button size="sm" onClick={() => void addQueue()} disabled={busy} data-testid="add-queue">
                      Add queue trigger
                    </Button>
                  </div>
                  {concurrencyError && (
                    <p className="text-xs text-danger" role="alert" data-testid="queue-form-error">
                      {concurrencyError}
                    </p>
                  )}
                </div>
              )}
            </Toolbar>
            <p className="mt-2 text-[11px] text-ink-muted">Schedules fire only while the Platform API is running. They are checked about every 15 seconds.</p>
          </div>
          )}

          {triggers === null && !error ? (
            <p className="text-xs text-ink-muted">Loading triggers…</p>
          ) : triggers && triggers.length === 0 ? (
            <p className="text-xs text-ink-muted" data-testid="triggers-empty">
              No triggers yet. Runs only start when you press Run.
            </p>
          ) : (
            <ul className="flex flex-col gap-2" aria-label="Triggers">
              {triggers?.map((t) => (
                <li key={t.triggerId} className="rounded-md border border-line bg-surface p-3" data-testid={`trigger-${t.triggerId}`}>
                  <div className="flex items-center gap-2">
                    <span className="rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs text-ink">{t.triggerType === 'Cron' ? 'Schedule' : t.triggerType}</span>
                    <span className="text-sm text-ink">
                      {t.triggerType === 'Cron' ? describeCron(t.cronExpression) : t.triggerType === 'Queue' ? `Queue: ${queueName(t.queueId)}` : 'Webhook'}
                    </span>
                    {!t.isEnabled && <span className="text-xs text-ink-muted">(disabled)</span>}
                    <div className="flex-1" />
                    {canAuthor && (
                    <Button
                      size="sm"
                      variant={t.isEnabled ? 'primary' : 'secondary'}
                      onClick={() => void toggle(t)}
                      disabled={busy}
                      aria-pressed={t.isEnabled}
                      data-testid={`toggle-${t.triggerId}`}
                    >
                      {t.isEnabled ? 'Enabled - click to disable' : 'Disabled - click to enable'}
                    </Button>
                    )}
                    {canAuthor && (
                      <Button size="sm" variant="secondary" onClick={() => setDeleting(t)} disabled={busy} aria-label={`Delete ${t.triggerType} trigger`} data-testid={`delete-${t.triggerId}`}>
                        Delete
                      </Button>
                    )}
                  </div>

                  {t.triggerType === 'Cron' ? (
                    <p className="mt-1 text-xs text-ink-soft">
                      <span className="font-mono">{t.cronExpression}</span> (UTC)
                      {t.isEnabled && t.nextFireUtc && <span title={t.nextFireUtc}> · next {relativeTime(t.nextFireUtc, nowMs)}</span>}
                      <span title={t.lastFiredUtc ?? undefined}> · last fired {relativeTime(t.lastFiredUtc, nowMs)}</span>
                    </p>
                  ) : t.triggerType === 'Queue' ? (
                    <div className="mt-1 flex flex-wrap items-center gap-2 text-xs text-ink-soft" data-testid={`queue-row-${t.triggerId}`}>
                      <span>
                        Queue <span className="font-medium text-ink">{queueName(t.queueId)}</span> · max concurrency{' '}
                        <span data-testid={`concurrency-${t.triggerId}`}>{t.maxConcurrency ?? 1}</span> · one run per item
                      </span>
                      {canAuthor && (
                        <>
                          <input
                            type="number"
                            min={1}
                            value={edits[t.triggerId] ?? String(t.maxConcurrency ?? 1)}
                            onChange={(e) => setEdits((prev) => ({ ...prev, [t.triggerId]: e.target.value }))}
                            aria-label="Max concurrency"
                            className="w-16 rounded-sm border border-border bg-surface px-2 py-1 text-xs text-ink"
                            data-testid={`concurrency-input-${t.triggerId}`}
                          />
                          <Button
                            size="sm"
                            onClick={() => void saveConcurrency(t)}
                            disabled={busy || edits[t.triggerId] === undefined || edits[t.triggerId] === String(t.maxConcurrency ?? 1)}
                            data-testid={`save-concurrency-${t.triggerId}`}
                          >
                            Save
                          </Button>
                        </>
                      )}
                    </div>
                  ) : (
                    <div className="mt-1 flex flex-col gap-1">
                      <div className="flex items-center gap-2">
                        <code className="min-w-0 flex-1 break-all rounded-sm border border-border bg-surface-2 px-2 py-1 font-mono text-xs text-ink">{webhookUrl(t.triggerId)}</code>
                        <Button size="sm" onClick={() => void copy(`url-${t.triggerId}`, webhookUrl(t.triggerId))}>
                          {copied === `url-${t.triggerId}` ? 'Copied' : 'Copy URL'}
                        </Button>
                        <Button size="sm" onClick={() => void copy(`curl-${t.triggerId}`, webhookCurl(t.triggerId, revealed?.triggerId === t.triggerId ? revealed.secret : null))}>
                          {copied === `curl-${t.triggerId}` ? 'Copied' : 'Copy curl'}
                        </Button>
                      </div>
                      <p className="text-xs text-ink-soft">
                        POST with header <span className="font-mono">X-Webhook-Secret</span>. Send <span className="font-mono">X-Idempotency-Key</span> to make retries safe.
                        <span title={t.lastFiredUtc ?? undefined}> Last fired {relativeTime(t.lastFiredUtc, nowMs)}.</span>
                      </p>
                    </div>
                  )}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
      {deleting && (
        <ConfirmDialog title="Delete trigger" confirmLabel="Delete" tone="danger" busy={busy} onConfirm={() => void confirmDelete()} onCancel={() => setDeleting(null)}>
          Delete this {deleting.triggerType === 'Cron' ? 'schedule' : deleting.triggerType.toLowerCase()} trigger? It stops starting runs and disappears from this list. Runs it already started keep their history.
        </ConfirmDialog>
      )}
    </section>
  );
}
