// File: TriggersPanel.tsx
// The Triggers tab of the workflow release page (moved here from Studio's bottom drawer): list a workflow's triggers, add a
// schedule or a webhook, and turn each on or off. Both kinds start the version PROMOTED to the
// served environment with an empty input - never the draft - which the panel says up front.
//
// Webhook secret handling: the Registry generates the secret and returns it exactly once, in the
// create response. It is held only in this component's state, shown in a dismissible box with a copy
// button and a plain "cannot be shown again" warning, and dropped on dismiss, on workflow change
// and on unmount. It is never written to storage, the URL, or a log.

import { useCallback, useEffect, useState } from 'react';
import { ApiError } from '../../api/errors';
import { PERMISSIONS, useHasPermission } from '../../auth/permissions';
import type { ITriggersClient, TriggerDto } from '../../studio/api/triggersClient';
import { RUN_ENVIRONMENT } from '../../studio/domain/runs/runView';
import { SCHEDULE_PRESETS, cronShapeError, describeCron, relativeTime, webhookCurl, webhookUrl } from '../../studio/domain/runs/triggerFormat';

/** Props for {@link TriggersPanel}. */
export interface TriggersPanelProps {
  readonly workflowId: string;
  readonly client: ITriggersClient;
  /** Shows a Close link when given (a drawer host); the release page's tab passes none. */
  readonly onClose?: () => void;
}

/** A just-created webhook whose secret is on screen. */
interface RevealedSecret {
  readonly triggerId: string;
  readonly secret: string;
}

/** Manage triggers for the open workflow. */
export function TriggersPanel({ workflowId, client, onClose }: TriggersPanelProps) {
  // Adding and toggling triggers need workflows.author (UX only; the Registry re-checks every call).
  const canAuthor = useHasPermission(PERMISSIONS.workflowsAuthor);
  const [triggers, setTriggers] = useState<TriggerDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [revealed, setRevealed] = useState<RevealedSecret | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const [preset, setPreset] = useState(SCHEDULE_PRESETS[1].cron);
  const [custom, setCustom] = useState('');
  const [cronError, setCronError] = useState<string | null>(null);
  const [nowMs, setNowMs] = useState(() => Date.now());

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
          Each firing runs the version promoted to {RUN_ENVIRONMENT} with an empty input. A webhook&apos;s request body is not passed to the run.
        </span>
        <div className="flex-1" />
        {onClose && (
          <button type="button" onClick={onClose} aria-label="Close triggers panel" className="text-xs text-ink-soft underline">
            Close
          </button>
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
                <button type="button" onClick={() => void copy('secret', revealed.secret)} className="rounded-sm border border-border bg-surface px-2 py-1 text-xs text-ink">
                  {copied === 'secret' ? 'Copied' : 'Copy secret'}
                </button>
              </div>
              <button type="button" onClick={() => setRevealed(null)} className="mt-2 rounded-md bg-accent px-3 py-1 text-xs text-accent-ink" data-testid="webhook-secret-dismiss">
                I have saved it
              </button>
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
            <div className="flex flex-wrap items-end gap-3">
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
                  <button
                    type="button"
                    onClick={() => void addSchedule()}
                    disabled={busy}
                    className="rounded-md bg-accent px-3 py-1 text-xs text-accent-ink disabled:opacity-50"
                    data-testid="add-schedule"
                  >
                    Add schedule
                  </button>
                </div>
                {cronError && (
                  <p className="text-xs text-danger" role="alert" data-testid="cron-error">
                    {cronError}
                  </p>
                )}
              </div>
              <button
                type="button"
                onClick={() => void addWebhook()}
                disabled={busy}
                className="rounded-md border border-border bg-surface px-3 py-1 text-xs text-ink disabled:opacity-50"
                data-testid="add-webhook"
              >
                Add webhook
              </button>
            </div>
            <p className="mt-2 text-[11px] text-ink-muted">Schedules fire only while the Workflow Registry Worker is running. They are checked about every 15 seconds.</p>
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
                    <span className="text-sm text-ink">{t.triggerType === 'Cron' ? describeCron(t.cronExpression) : 'Webhook'}</span>
                    {!t.isEnabled && <span className="text-xs text-ink-muted">(disabled)</span>}
                    <div className="flex-1" />
                    {canAuthor && (
                    <button
                      type="button"
                      onClick={() => void toggle(t)}
                      disabled={busy}
                      aria-pressed={t.isEnabled}
                      className={`rounded-sm border px-2 py-1 text-xs disabled:opacity-50 ${t.isEnabled ? 'border-accent text-accent' : 'border-border text-ink'}`}
                      data-testid={`toggle-${t.triggerId}`}
                    >
                      {t.isEnabled ? 'Enabled - click to disable' : 'Disabled - click to enable'}
                    </button>
                    )}
                  </div>

                  {t.triggerType === 'Cron' ? (
                    <p className="mt-1 text-xs text-ink-soft">
                      <span className="font-mono">{t.cronExpression}</span> (UTC)
                      {t.isEnabled && t.nextFireUtc && <span title={t.nextFireUtc}> · next {relativeTime(t.nextFireUtc, nowMs)}</span>}
                      <span title={t.lastFiredUtc ?? undefined}> · last fired {relativeTime(t.lastFiredUtc, nowMs)}</span>
                    </p>
                  ) : (
                    <div className="mt-1 flex flex-col gap-1">
                      <div className="flex items-center gap-2">
                        <code className="min-w-0 flex-1 break-all rounded-sm border border-border bg-surface-2 px-2 py-1 font-mono text-xs text-ink">{webhookUrl(t.triggerId)}</code>
                        <button type="button" onClick={() => void copy(`url-${t.triggerId}`, webhookUrl(t.triggerId))} className="rounded-sm border border-border bg-surface px-2 py-1 text-xs text-ink">
                          {copied === `url-${t.triggerId}` ? 'Copied' : 'Copy URL'}
                        </button>
                        <button
                          type="button"
                          onClick={() => void copy(`curl-${t.triggerId}`, webhookCurl(t.triggerId, revealed?.triggerId === t.triggerId ? revealed.secret : null))}
                          className="rounded-sm border border-border bg-surface px-2 py-1 text-xs text-ink"
                        >
                          {copied === `curl-${t.triggerId}` ? 'Copied' : 'Copy curl'}
                        </button>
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
    </section>
  );
}
