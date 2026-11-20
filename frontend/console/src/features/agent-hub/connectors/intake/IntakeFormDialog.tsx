/**
 * File: IntakeFormDialog.tsx
 * Added 2026-11-20 (build-email-intake). The create and edit form of an email intake, in the shared Dialog: the folder to watch,
 * what happens to a message once it is stored (mark it with a keyword, or mark it and move it to a folder), the optional filters
 * (from, subject contains, has attachment) with the note that filters are a convenience and not security (EI-C20), the poll
 * interval (60 to 86,400 seconds), the cap per check, the allowed attachment kinds, and the target: a queue or a promoted
 * workflow of THIS project. The queues and workflows offered are the project's own (the server also refuses any other). The
 * intake is created Stopped; starting it is a separate, deliberate action. Every error sentence is plain text.
 */
import { useId, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { IntakeView } from '@/shared/api/IIntakeClient';
import { Alert, Button } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { HubLoadNotice } from '../../HubParts';
import { useHubLoad } from '../../useHubLoad';
import { ATTACHMENT_KINDS, FILTER_NOTE, POLL_MAX, POLL_MIN, describeIntakeFailure, emptyIntakeForm, formFromIntake, toIntakeInput, validateIntakeForm, type IntakeFormValues } from './intakeModel';

/** One labelled text-like field with its help and problem lines wired for assistive technology. */
function TextField({ label, value, onChange, problem, help, disabled, type = 'text', maxLength }: { label: string; value: string; onChange(v: string): void; problem?: string; help?: string; disabled?: boolean; type?: 'text' | 'number'; maxLength?: number }) {
  const id = useId();
  const described = [help ? `${id}-help` : null, problem ? `${id}-err` : null].filter(Boolean).join(' ') || undefined;
  return (
    <div>
      <label className="field-label" htmlFor={id}>
        {label}
      </label>
      <input id={id} className="field-input" type={type} inputMode={type === 'number' ? 'numeric' : undefined} value={value} maxLength={maxLength} disabled={disabled} aria-invalid={problem ? true : undefined} aria-describedby={described} onChange={(e) => onChange(e.target.value)} />
      {help && (
        <p id={`${id}-help`} className="mt-1 text-xs text-ink-muted">
          {help}
        </p>
      )}
      {problem && (
        <p id={`${id}-err`} role="alert" className="mt-1 text-xs text-danger">
          {problem}
        </p>
      )}
    </div>
  );
}

/**
 * The intake form dialog.
 * @param props The project, the mailbox connection id, the intake being edited (null to create), and the close and saved callbacks.
 * @returns A dialog with the form, the refusal (if any) and Save and Cancel.
 * @remarks
 * Steps:
 * 1. Load the project's queues and workflows for the target pickers.
 * 2. Save checks the form with the server's rules, then creates or updates; a refusal is worded (a 400 lists its field codes, a 409 or 403 its code) and the dialog stays open so nothing typed is lost.
 * 3. A new intake is created Stopped; the dialog says so.
 */
export function IntakeFormDialog({ projectId, connectionId, intake, onClose, onSaved }: { projectId: string; connectionId: string; intake: IntakeView | null; onClose(): void; onSaved(message: string): void }) {
  const { intakeClient, queueClient, workflowDefinitionClient } = useClients();
  const [values, setValues] = useState<IntakeFormValues>(intake ? formFromIntake(intake) : emptyIntakeForm());
  const [showProblems, setShowProblems] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string[] | null>(null);
  const targets = useHubLoad(async () => {
    const [queues, workflows] = await Promise.all([queueClient.listQueues(projectId), workflowDefinitionClient.listWorkflows(projectId)]);
    return { queues: queues.filter((q) => q.projectId === projectId), workflows: workflows.filter((w) => w.projectId === projectId) };
  }, [queueClient, workflowDefinitionClient, projectId]);
  const problems = validateIntakeForm(values);
  const shown = showProblems ? problems : {};
  const set = <K extends keyof IntakeFormValues>(key: K, v: IntakeFormValues[K]) => setValues((prev) => ({ ...prev, [key]: v }));

  /** Saves after the checks. */
  async function save() {
    setShowProblems(true);
    if (Object.keys(problems).length > 0) return;
    setBusy(true);
    setFailure(null);
    try {
      const body = toIntakeInput(values, connectionId);
      if (intake) await intakeClient.updateIntake(projectId, intake.intakeId, body);
      else await intakeClient.createIntake(projectId, body);
      onSaved(intake ? 'Intake saved.' : 'Intake created. It is stopped: start it when you are ready.');
    } catch (e) {
      setFailure(describeIntakeFailure(e, intake ? 'change this intake' : 'create an intake'));
    } finally {
      setBusy(false);
    }
  }

  const ready = targets.state.status === 'ready' ? targets.state.data : null;
  return (
    <Dialog title={intake ? 'Edit intake' : 'New intake'} onClose={onClose} widthClass="max-w-2xl">
      <div className="flex flex-col gap-4" data-testid="intake-form">
        <TextField label="Name" value={values.name} maxLength={200} onChange={(v) => set('name', v)} problem={shown.name} />

        <fieldset className="flex flex-col gap-3 rounded-md border border-line p-3">
          <legend className="px-1 text-xs font-semibold uppercase tracking-wide text-ink-muted">What to read</legend>
          <TextField label="Folder to watch" value={values.folder} maxLength={255} onChange={(v) => set('folder', v)} problem={shown.folder} help="The mailbox folder, such as INBOX. The connection wizard's Discover step lists the exact folder names." />
          <div>
            <label className="field-label" htmlFor="intake-action">
              After a message is stored
            </label>
            <select id="intake-action" className="field-input" value={values.processedAction} onChange={(e) => set('processedAction', e.target.value as IntakeFormValues['processedAction'])}>
              <option value="Keyword">Mark it with a keyword</option>
              <option value="Move">Mark it with a keyword and move it to a folder</option>
            </select>
            <p className="mt-1 text-xs text-ink-muted">Either way each message is handled once. A keyword needs a server that accepts custom keywords; moving needs a server that supports MOVE. The connection's Test says what yours supports.</p>
          </div>
          {values.processedAction === 'Move' && <TextField label="Move handled messages to" value={values.moveFolder} maxLength={255} onChange={(v) => set('moveFolder', v)} problem={shown.moveFolder} />}
        </fieldset>

        <fieldset className="flex flex-col gap-3 rounded-md border border-line p-3">
          <legend className="px-1 text-xs font-semibold uppercase tracking-wide text-ink-muted">Filters (optional)</legend>
          <Alert tone="info" title="Filters are not security">
            {FILTER_NOTE}
          </Alert>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <TextField label="From" value={values.fromFilter} maxLength={254} onChange={(v) => set('fromFilter', v)} problem={shown.fromFilter} help="An address or a whole domain, such as @supplier.example." />
            <TextField label="Subject contains" value={values.subjectContains} maxLength={200} onChange={(v) => set('subjectContains', v)} problem={shown.subjectContains} />
          </div>
          <label className="flex items-center gap-2 text-sm text-ink">
            <input type="checkbox" checked={values.hasAttachment} onChange={(e) => set('hasAttachment', e.target.checked)} />
            Only messages that have an attachment
          </label>
        </fieldset>

        <fieldset className="flex flex-col gap-3 rounded-md border border-line p-3">
          <legend className="px-1 text-xs font-semibold uppercase tracking-wide text-ink-muted">How often and how much</legend>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <TextField label="Check every (seconds)" type="number" value={values.pollIntervalSeconds} onChange={(v) => set('pollIntervalSeconds', v)} problem={shown.pollIntervalSeconds} help={`From ${POLL_MIN} to ${POLL_MAX.toLocaleString()}. The platform never checks a mailbox more often than once a minute.`} />
            <TextField label="Messages per check" type="number" value={values.maxMessagesPerCycle} onChange={(v) => set('maxMessagesPerCycle', v)} problem={shown.maxMessagesPerCycle} help="From 1 to 50. The rest wait for the next check." />
          </div>
          <div role="group" aria-labelledby="intake-kinds-label">
            <p id="intake-kinds-label" className="field-label">
              Attachments to keep
            </p>
            <div className="flex flex-wrap gap-x-4 gap-y-1">
              {ATTACHMENT_KINDS.map((k) => (
                <label key={k.key} className="flex items-center gap-2 text-sm text-ink">
                  <input type="checkbox" checked={values.allowedKinds.includes(k.key)} onChange={(e) => set('allowedKinds', e.target.checked ? [...values.allowedKinds, k.key] : values.allowedKinds.filter((x) => x !== k.key))} />
                  {k.label}
                </label>
              ))}
            </div>
            <p className="mt-1 text-xs text-ink-muted">The type is checked from the file's content, not its name. Anything else, and any file over the size limit, is refused and listed with its reason. Macro workbooks are always refused.</p>
            {shown.allowedKinds && (
              <p role="alert" className="mt-1 text-xs text-danger">
                {shown.allowedKinds}
              </p>
            )}
          </div>
        </fieldset>

        <fieldset className="flex flex-col gap-3 rounded-md border border-line p-3">
          <legend className="px-1 text-xs font-semibold uppercase tracking-wide text-ink-muted">Where each message goes</legend>
          <HubLoadNotice loading={targets.state.status === 'loading'} error={targets.state.status === 'error' ? targets.state.error : null} noun="this project's queues and workflows" onRetry={targets.reload} />
          <div role="radiogroup" aria-label="Target" className="flex flex-wrap gap-4 text-sm text-ink">
            <label className="flex items-center gap-2">
              <input type="radio" name="intake-target" checked={values.targetKind === 'Queue'} onChange={() => set('targetKind', 'Queue')} />
              Add an item to a queue
            </label>
            <label className="flex items-center gap-2">
              <input type="radio" name="intake-target" checked={values.targetKind === 'Workflow'} onChange={() => set('targetKind', 'Workflow')} />
              Start a workflow run
            </label>
          </div>
          {values.targetKind === 'Queue' ? (
            <div>
              <label className="field-label" htmlFor="intake-queue">
                Queue
              </label>
              <select id="intake-queue" className="field-input" value={values.targetQueueId} onChange={(e) => set('targetQueueId', e.target.value)} aria-invalid={shown.targetQueueId ? true : undefined}>
                <option value="">Choose a queue</option>
                {(ready?.queues ?? []).map((q) => (
                  <option key={q.queueId} value={q.queueId}>
                    {q.name}
                  </option>
                ))}
              </select>
              {ready && ready.queues.length === 0 && <p className="mt-1 text-xs text-ink-muted">This project has no queue of its own yet. Create one on the Queues page first.</p>}
              {shown.targetQueueId && (
                <p role="alert" className="mt-1 text-xs text-danger">
                  {shown.targetQueueId}
                </p>
              )}
            </div>
          ) : (
            <div>
              <label className="field-label" htmlFor="intake-workflow">
                Workflow
              </label>
              <select id="intake-workflow" className="field-input" value={values.targetWorkflowId} onChange={(e) => set('targetWorkflowId', e.target.value)} aria-invalid={shown.targetWorkflowId ? true : undefined}>
                <option value="">Choose a workflow</option>
                {(ready?.workflows ?? []).map((w) => (
                  <option key={w.workflowId} value={w.workflowId}>
                    {w.name}
                  </option>
                ))}
              </select>
              <p className="mt-1 text-xs text-ink-muted">The run uses the version that is promoted when each message arrives. A workflow with no promoted version pauses the intake.</p>
              {shown.targetWorkflowId && (
                <p role="alert" className="mt-1 text-xs text-danger">
                  {shown.targetWorkflowId}
                </p>
              )}
            </div>
          )}
        </fieldset>

        {failure && (
          <Alert tone="danger" title="Not saved">
            <ul className="list-disc pl-5">
              {failure.map((f) => (
                <li key={f}>{f}</li>
              ))}
            </ul>
          </Alert>
        )}
        <div className="flex justify-end gap-2">
          <Button onClick={onClose} disabled={busy}>
            Cancel
          </Button>
          <Button variant="primary" disabled={busy} onClick={() => void save()}>
            {busy ? 'Saving...' : intake ? 'Save intake' : 'Create intake'}
          </Button>
        </div>
      </div>
    </Dialog>
  );
}
