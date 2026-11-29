/**
 * File: MailboxDetailsSection.tsx
 * Added 2026-11-20 (build-email-intake). The Details tab's section for a mailbox connection: the IMAP server, port and security
 * of the working revision, drawn from the SAME type schema as the wizard (so a new field needs no change here) and read through
 * the mailbox details API. A Draft revision can be edited and saved; a revision that is submitted, Active or older is FROZEN with
 * its approval and is shown read-only with the reason. The login is not part of the details: it is picked by name in the wizard
 * and its user name and password stay in the vault. There is no plaintext security choice anywhere. The sending block gets the
 * connection id, whether an Active (approved) revision exists and whether the form is saved, for its "Send a test email to me" button.
 */
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionTypeCard } from '@/shared/api/IConnectionWizardClient';
import type { ConnectionRevisionRecord } from '@/shared/api/IConnectorFrameworkClient';
import type { MailboxDetails } from '@/shared/api/IIntakeClient';
import { Alert, Button, ReadOnlyNote } from '@/shared/ui';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { FailureAlert, describeFrameworkFailure, type FrameworkFailure } from './connectorDisplay';
import { Field } from './wizard/DetailsStep';
import { mailboxAdapter } from './wizard/mailboxAdapter';
import { validateDetails, type DetailsValues } from './wizard/wizardModel';

/**
 * The mailbox details of the working revision.
 * @param props The connection id, the revision whose details are shown (the Draft, else the newest), and whether the user may manage connectors.
 * @returns Loading or error notices, or the schema-driven form with Save details when it can be edited.
 * @remarks Steps: load the revision's details and the mailbox type card (for the schema) together; draw the server, port and security fields; a Draft with `connectors.manage` is editable, any other revision is read-only with the reason; Save checks the form then PUTs it, and a 409 or 400 is worded.
 */
export function MailboxDetailsSection({ connectionId, revision, canManage, approved = false, pollMs }: { connectionId: string; revision: ConnectionRevisionRecord | undefined; canManage: boolean; approved?: boolean; pollMs?: number }) {
  const { intakeClient, connectionWizardClient } = useClients();
  const load = useHubLoad(async () => {
    if (!revision) return null;
    const [details, types] = await Promise.all([intakeClient.getMailboxDetails(connectionId, revision.revisionId), connectionWizardClient.listTypes()]);
    return { details, card: types.find((t) => t.typeKey === 'mailbox') ?? null };
  }, [intakeClient, connectionWizardClient, connectionId, revision?.revisionId]);
  if (!revision) return <ReadOnlyNote>This connection has no revision yet.</ReadOnlyNote>;
  if (load.state.status !== 'ready') return <HubLoadNotice loading={load.state.status === 'loading'} error={load.state.status === 'error' ? load.state.error : null} noun="the mailbox details" onRetry={load.reload} />;
  const data = load.state.data;
  if (!data || !data.card) return <ReadOnlyNote>The details of this connection are not available.</ReadOnlyNote>;
  return <Form key={`${revision.revisionId}:${revision.rowVersion}`} connectionId={connectionId} revision={revision} canManage={canManage} approved={approved} pollMs={pollMs} details={data.details} card={data.card} />;
}

/**
 * The form once the details and schema are loaded.
 * @param props The ids, the revision, the permission, the loaded details and the card.
 * @returns The fields, the frozen or permission note and the save button for a Draft.
 */
function Form({ connectionId, revision, canManage, approved, pollMs, details, card }: { connectionId: string; revision: ConnectionRevisionRecord; canManage: boolean; approved: boolean; pollMs?: number; details: MailboxDetails; card: ConnectionTypeCard }) {
  const { intakeClient } = useClients();
  const [values, setValues] = useState<DetailsValues>(mailboxAdapter.fromDetails(details));
  const [saved, setSaved] = useState<string>(JSON.stringify(mailboxAdapter.fromDetails(details)));
  const [showProblems, setShowProblems] = useState(false);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const fields = (card.formSchema?.fields ?? []).filter((f) => mailboxAdapter.detailFieldNames.includes(f.name));
  const frozen = revision.status !== 'Draft';
  const editable = !frozen && canManage;
  const problems = validateDetails(fields, values, card);
  const dirty = JSON.stringify(values) !== saved;

  /** Saves the details of the Draft after checking the form. */
  async function save() {
    setShowProblems(true);
    if (Object.keys(problems).length > 0) return;
    setBusy(true);
    setFailure(null);
    setNotice(null);
    try {
      const result = await intakeClient.putMailboxDetails(connectionId, mailboxAdapter.toDetails(values));
      const next = mailboxAdapter.fromDetails(result);
      setValues(next);
      setSaved(JSON.stringify(next));
      setNotice('Details saved. Run the test again if you changed the server or port.');
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'save these details'));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-label="Mailbox details" className="flex flex-col gap-3" data-testid="mailbox-details">
      <h3 className="font-display text-lg font-semibold text-ink">Mailbox details</h3>
      {frozen && <ReadOnlyNote>{`These details belong to revision ${revision.revisionNumber}, which is ${revision.status}. They are frozen together with the revision and cannot be changed.`}</ReadOnlyNote>}
      {!frozen && !canManage && <ReadOnlyNote>You can view these details, but changing them needs permission to manage connectors.</ReadOnlyNote>}
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        {fields.map((f) => (
          <Field key={f.name} field={f} value={values[f.name] ?? ''} problem={showProblems ? problems[f.name] : undefined} scopes={null} disabled={!editable} onChange={(v) => setValues({ ...values, [f.name]: v })} />
        ))}
      </div>
      {mailboxAdapter.extraSection && <mailboxAdapter.extraSection values={values} problems={showProblems ? problems : {}} onValues={setValues} disabled={!editable} testEmail={{ connectionId, approved, saved: !dirty, pollMs }} />}
      <p className="text-xs text-ink-muted">Microsoft 365 is not available yet. The mailbox login (user name and password) stays in the vault and is picked by name in the wizard.</p>
      {notice && <Alert tone="success">{notice}</Alert>}
      {failure && <FailureAlert failure={failure} />}
      {editable && (
        <div>
          <Button variant="primary" disabled={busy || !dirty} onClick={() => void save()}>
            Save details
          </Button>
        </div>
      )}
    </section>
  );
}
