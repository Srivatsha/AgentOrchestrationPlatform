/**
 * File: IntakeMessagesTable.tsx
 * Added 2026-11-20 (build-email-intake). The recent-messages table of one intake: state, the reason in plain words, the sender's
 * DOMAIN, when it was received, how many attachments were accepted and refused, and a link to the queue item's queue or the run
 * the message produced. The server never sends a subject, body, sender address or file name on this list, so none can appear;
 * every cell is plain text, and the only links go to the Console's own pages (never to anything from a message). A state filter
 * narrows the list; the list refreshes on request.
 */
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { useClients } from '@/shared/api/ClientProvider';
import type { IntakeMessageState } from '@/shared/api/IIntakeClient';
import { Button } from '@/shared/ui';
import { HubLoadNotice } from '../../HubParts';
import { useHubLoad } from '../../useHubLoad';
import { formatWhen } from '../connectorDisplay';
import { MESSAGE_STATE_WORDS, describeAttachments, describeReason } from './intakeModel';

const STATES: IntakeMessageState[] = ['Claimed', 'Stored', 'Delivered', 'Refused', 'Skipped', 'Failed'];

/** The tone classes of a state chip, from the shared status tokens. */
const STATE_TONE: Record<IntakeMessageState, string> = {
  Claimed: 'bg-accent-tint text-accent',
  Stored: 'bg-warning-tint text-warning',
  Delivered: 'bg-success-tint text-success',
  Refused: 'bg-danger-tint text-danger',
  Skipped: 'bg-surface-2 text-ink-muted',
  Failed: 'bg-danger-tint text-danger',
};

/**
 * The recent messages of an intake.
 * @param props The project and the intake.
 * @returns A state filter, a Refresh button and the table (or an empty or error notice).
 * @remarks Steps: load up to 50 recent messages (optionally of one state); each row shows the state chip, the reason in words, the sender domain, the received time (or the time intake saw it), the attachment counts, and a link to the run or the project's queues for a queue item.
 */
export function IntakeMessagesTable({ projectId, intakeId }: { projectId: string; intakeId: string }) {
  const { intakeClient } = useClients();
  const [state, setState] = useState<IntakeMessageState | ''>('');
  const load = useHubLoad(() => intakeClient.listMessages(projectId, intakeId, { state: state || undefined, take: 50 }), [intakeClient, projectId, intakeId, state]);
  return (
    <section aria-label="Recent messages" className="flex flex-col gap-2" data-testid="intake-messages">
      <div className="flex flex-wrap items-end gap-3">
        <h4 className="font-display text-base font-semibold text-ink">Recent messages</h4>
        <div>
          <label className="field-label" htmlFor={`msg-state-${intakeId}`}>
            State
          </label>
          <select id={`msg-state-${intakeId}`} className="field-input w-auto py-1 text-xs" value={state} onChange={(e) => setState(e.target.value as IntakeMessageState | '')}>
            <option value="">All</option>
            {STATES.map((s) => (
              <option key={s} value={s}>
                {MESSAGE_STATE_WORDS[s]}
              </option>
            ))}
          </select>
        </div>
        <Button size="sm" onClick={load.reload}>
          Refresh
        </Button>
      </div>
      <HubLoadNotice loading={load.state.status === 'loading'} error={load.state.status === 'error' ? load.state.error : null} noun="the recent messages" onRetry={load.reload} />
      {load.state.status === 'ready' && load.state.data.length === 0 && <p className="text-sm text-ink-soft">{state ? 'No messages in this state.' : 'No messages yet. They appear here after the first check finds mail.'}</p>}
      {load.state.status === 'ready' && load.state.data.length > 0 && (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table text-xs">
            <caption className="sr-only">Recent messages of this intake</caption>
            <thead>
              <tr>
                <th scope="col">State</th>
                <th scope="col">Reason</th>
                <th scope="col">Sender domain</th>
                <th scope="col">Received</th>
                <th scope="col">Attachments</th>
                <th scope="col">Result</th>
              </tr>
            </thead>
            <tbody>
              {load.state.data.map((m) => (
                <tr key={m.messageId} data-testid={`intake-message-${m.state}`}>
                  <td>
                    <span className={`inline-flex rounded-sm px-1.5 py-0.5 font-medium ${STATE_TONE[m.state] ?? 'bg-surface-2 text-ink-muted'}`}>{MESSAGE_STATE_WORDS[m.state] ?? m.state}</span>
                  </td>
                  <td className="max-w-xs text-ink-soft">{describeReason(m.reasonCode)}</td>
                  <td className="font-mono">{m.senderDomain ?? '—'}</td>
                  <td>{formatWhen(m.receivedAt ?? m.createdAt)}</td>
                  <td>{describeAttachments(m)}</td>
                  <td>
                    {m.runId && (
                      <Link className="text-accent underline" to={`/runs/${encodeURIComponent(m.runId)}`}>
                        Open the run
                      </Link>
                    )}
                    {!m.runId && m.queueItemId && (
                      <Link className="text-accent underline" to={`/queues?projectId=${encodeURIComponent(projectId)}`}>
                        Open the queues
                      </Link>
                    )}
                    {!m.runId && !m.queueItemId && <span className="text-ink-muted">—</span>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <p className="text-xs text-ink-muted">This list shows states and counts only. It never shows a message's subject, text, address or file names.</p>
    </section>
  );
}
