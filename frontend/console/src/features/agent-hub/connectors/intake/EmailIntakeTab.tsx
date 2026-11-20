/**
 * File: EmailIntakeTab.tsx
 * Added 2026-11-20 (build-email-intake). The "Email intake" tab of a mailbox connection (Agent Hub > Connections > a mailbox >
 * Email intake). An intake belongs to a PROJECT, so the tab works in the project held in the URL (`projectId`, the same
 * parameter every page uses; with none chosen it asks for one, never picking silently). It lists the project's intakes that read
 * THIS connection, each with its status in words, the paused reason when the platform paused it, the last check's counts, and its
 * actions: Start, Stop (confirmed, per section 23), Edit and Delete (confirmed) and a Messages toggle that shows the recent-messages
 * table. Start, Stop, Edit and Delete are offered only to people holding `intake.manage` (UX only: the server decides). A connection
 * with no approved revision cannot be read, so the tab says a second person must approve it first.
 */
import { useState } from 'react';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { useClients } from '@/shared/api/ClientProvider';
import { useProjects } from '@/shared/hooks/useProjects';
import type { ConnectionSummary } from '@/shared/api/IConnectorFrameworkClient';
import type { IntakeView } from '@/shared/api/IIntakeClient';
import { Alert, Button, ReadOnlyNote } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { HubLoadNotice } from '../../HubParts';
import { useHubLoad } from '../../useHubLoad';
import { formatWhen } from '../connectorDisplay';
import { IntakeFormDialog } from './IntakeFormDialog';
import { IntakeMessagesTable } from './IntakeMessagesTable';
import { STATUS_WORDS, describeIntakeFailure, describeLastCycle, describePausedReason } from './intakeModel';

/** The tone classes of a status chip, from the shared status tokens. */
const STATUS_TONE: Record<IntakeView['status'], string> = {
  Running: 'bg-success-tint text-success',
  Stopped: 'bg-surface-2 text-ink-muted',
  Paused: 'bg-warning-tint text-warning',
};

/** A confirmation waiting for the user's answer. */
type Pending = { kind: 'stop' | 'delete'; intake: IntakeView };

/**
 * The Email intake tab.
 * @param props The mailbox connection and whether it has an Active revision.
 * @returns The project choice, the intake list with actions, and the new and edit dialog.
 * @remarks
 * Steps:
 * 1. No project in the URL: ask for one with a picker that writes it to the URL.
 * 2. Load the project's intakes and keep the ones that read this connection.
 * 3. Start runs at once; Stop and Delete ask first. A refusal is worded under the list and the list reloads either way.
 * 4. New and Edit open the form dialog; Edit is offered only for a stopped or paused intake (the server refuses a running one).
 */
export function EmailIntakeTab({ connection, isActive }: { connection: ConnectionSummary; isActive: boolean }) {
  const { projectId, setProjectId } = useProjectScope();
  const { projects } = useProjects();
  const canManage = useHasPermission(PERMISSIONS.intakeManage);
  return (
    <section aria-label="Email intake" className="flex flex-col gap-4" data-testid="email-intake-tab">
      <p className="text-sm text-ink-soft">
        An intake reads one folder of this mailbox and turns each message into a queue item or a workflow run, exactly once. Message text and attachments are untrusted data: they are stored as text and files, never run or followed.
      </p>
      {!isActive && (
        <Alert tone="warning" title="This connection is not approved yet">
          An intake cannot start until a second person approves this connection. You can prepare intakes now.
        </Alert>
      )}
      <div className="flex flex-wrap items-end gap-3">
        <div>
          <label className="field-label" htmlFor="intake-project">
            Project
          </label>
          <select id="intake-project" className="field-input w-auto" value={projectId ?? ''} onChange={(e) => setProjectId(e.target.value || null)}>
            <option value="">Choose a project</option>
            {projects
              .filter((p) => p.statusCode === 'Active')
              .map((p) => (
                <option key={p.projectId} value={p.projectId}>
                  {p.name}
                </option>
              ))}
          </select>
        </div>
      </div>
      {!projectId ? <ReadOnlyNote>Choose the project whose intakes you want to see. Each intake feeds a queue or a workflow of one project.</ReadOnlyNote> : <IntakeList key={projectId} projectId={projectId} connection={connection} canManage={canManage} />}
    </section>
  );
}

/**
 * The intakes of one project that read one connection.
 * @param props The project, the connection and whether the user may manage intakes.
 * @returns The list with its actions, the confirmations and the dialog.
 */
function IntakeList({ projectId, connection, canManage }: { projectId: string; connection: ConnectionSummary; canManage: boolean }) {
  const { intakeClient } = useClients();
  const load = useHubLoad(async () => (await intakeClient.listIntakes(projectId)).filter((i) => i.connectionId === connection.connectionId), [intakeClient, projectId, connection.connectionId]);
  const [dialog, setDialog] = useState<{ intake: IntakeView | null } | null>(null);
  const [pending, setPending] = useState<Pending | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [failure, setFailure] = useState<string[] | null>(null);

  /** Runs one action on an intake, then reloads the list whether it worked or was refused. */
  async function act(intake: IntakeView, action: () => Promise<unknown>, done: string, what: string) {
    setBusy(intake.intakeId);
    setNotice(null);
    setFailure(null);
    setPending(null);
    try {
      await action();
      setNotice(done);
    } catch (e) {
      setFailure(describeIntakeFailure(e, what));
    } finally {
      setBusy(null);
      load.reload();
    }
  }

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="font-display text-lg font-semibold text-ink">Intakes</h3>
        {canManage ? (
          <Button variant="primary" onClick={() => setDialog({ intake: null })}>
            New intake
          </Button>
        ) : (
          <ReadOnlyNote>You can view intakes, but creating or changing them needs the intake permission.</ReadOnlyNote>
        )}
      </div>
      {notice && <Alert tone="success">{notice}</Alert>}
      {failure && (
        <Alert tone="danger" title="Not done">
          <ul className="list-disc pl-5">
            {failure.map((f) => (
              <li key={f}>{f}</li>
            ))}
          </ul>
        </Alert>
      )}
      <HubLoadNotice loading={load.state.status === 'loading'} error={load.state.status === 'error' ? load.state.error : null} noun="the intakes" onRetry={load.reload} />
      {load.state.status === 'ready' && load.state.data.length === 0 && <p className="text-sm text-ink-soft">No intake in this project reads this mailbox yet.</p>}
      {load.state.status === 'ready' &&
        load.state.data.map((i) => (
          <article key={i.intakeId} aria-label={`Intake ${i.name}`} className="flex flex-col gap-3 rounded-md border border-line bg-surface p-3" data-testid={`intake-${i.intakeId}`}>
            <header className="flex flex-wrap items-start justify-between gap-2">
              <div className="flex flex-col gap-1">
                <h4 className="font-display text-base font-semibold text-ink">{i.name}</h4>
                <span className={`inline-flex w-fit rounded-sm px-1.5 py-0.5 text-xs font-medium ${STATUS_TONE[i.status]}`} data-testid="intake-status">
                  {STATUS_WORDS[i.status]}
                </span>
              </div>
              <div className="flex flex-wrap items-center gap-2">
                {canManage && i.status !== 'Running' && (
                  <Button size="sm" variant="primary" disabled={busy === i.intakeId} aria-label={`Start ${i.name}`} onClick={() => void act(i, () => intakeClient.startIntake(projectId, i.intakeId), 'Intake started. It reads the mailbox from the next check.', 'start this intake')}>
                    {i.status === 'Paused' ? 'Start again' : 'Start'}
                  </Button>
                )}
                {canManage && i.status === 'Running' && (
                  <Button size="sm" disabled={busy === i.intakeId} aria-label={`Stop ${i.name}`} onClick={() => setPending({ kind: 'stop', intake: i })}>
                    Stop
                  </Button>
                )}
                {canManage && i.status !== 'Running' && (
                  <Button size="sm" aria-label={`Edit ${i.name}`} onClick={() => setDialog({ intake: i })}>
                    Edit
                  </Button>
                )}
                {canManage && i.status !== 'Running' && (
                  <Button size="sm" variant="danger-text" aria-label={`Delete ${i.name}`} onClick={() => setPending({ kind: 'delete', intake: i })}>
                    Delete
                  </Button>
                )}
                <Button size="sm" variant="ghost" aria-expanded={open === i.intakeId} aria-label={`Messages of ${i.name}`} onClick={() => setOpen(open === i.intakeId ? null : i.intakeId)}>
                  {open === i.intakeId ? 'Hide messages' : 'Messages'}
                </Button>
              </div>
            </header>
            {i.status === 'Paused' && (
              <Alert tone="warning" title="Paused by the platform">
                {describePausedReason(i.pausedReason)}
              </Alert>
            )}
            <dl className="grid grid-cols-1 gap-x-6 gap-y-1 text-sm sm:grid-cols-[10rem_1fr]">
              <dt className="text-ink-soft">Folder</dt>
              <dd className="font-mono text-xs">{i.folder}</dd>
              <dt className="text-ink-soft">After storing</dt>
              <dd>{i.processedAction === 'Move' ? `Mark and move to ${i.moveFolder ?? '?'}` : 'Mark with a keyword'}</dd>
              <dt className="text-ink-soft">Goes to</dt>
              <dd>{i.targetKind === 'Queue' ? 'A queue in this project' : 'A workflow run in this project'}</dd>
              <dt className="text-ink-soft">Checks</dt>
              <dd>{`Every ${i.pollIntervalSeconds} seconds, up to ${i.maxMessagesPerCycle} messages each time`}</dd>
              <dt className="text-ink-soft">Filters</dt>
              <dd>{[i.fromFilter ? `from ${i.fromFilter}` : null, i.subjectContains ? `subject contains "${i.subjectContains}"` : null, i.hasAttachment ? 'has an attachment' : null].filter(Boolean).join('; ') || 'None'}</dd>
              <dt className="text-ink-soft">Attachments kept</dt>
              <dd>{i.allowedKinds.length > 0 ? i.allowedKinds.join(', ').toUpperCase() : 'The platform default'}</dd>
              <dt className="text-ink-soft">Last check</dt>
              <dd data-testid="intake-last-cycle">
                {describeLastCycle(i)}
                {i.lastCycle && <span className="ml-1 text-xs text-ink-muted">{`(${formatWhen(i.lastCycle.startedAt)})`}</span>}
              </dd>
            </dl>
            {open === i.intakeId && <IntakeMessagesTable projectId={projectId} intakeId={i.intakeId} />}
          </article>
        ))}

      {dialog && (
        <IntakeFormDialog
          projectId={projectId}
          connectionId={connection.connectionId}
          intake={dialog.intake}
          onClose={() => setDialog(null)}
          onSaved={(m) => {
            setDialog(null);
            setFailure(null);
            setNotice(m);
            load.reload();
          }}
        />
      )}
      {pending && (
        <ConfirmDialog
          title={pending.kind === 'stop' ? `Stop ${pending.intake.name}` : `Delete ${pending.intake.name}`}
          confirmLabel={pending.kind === 'stop' ? 'Stop intake' : 'Delete intake'}
          tone="danger"
          busy={busy !== null}
          onCancel={() => setPending(null)}
          onConfirm={() => {
            const target = pending.intake;
            if (pending.kind === 'stop') void act(target, () => intakeClient.stopIntake(projectId, target.intakeId), 'Intake stopped. No more mail is read until you start it again.', 'stop this intake');
            else void act(target, () => intakeClient.deleteIntake(projectId, target.intakeId), 'Intake deleted.', 'delete this intake');
          }}
        >
          {pending.kind === 'stop'
            ? 'The intake stops reading the mailbox. Mail that stays in the folder is read again when you start the intake again. You can start it again at any time.'
            : 'The intake is removed. An intake that has received messages cannot be deleted: stop it instead.'}
        </ConfirmDialog>
      )}
    </div>
  );
}
