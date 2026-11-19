/**
 * File: RelationalDetailsSection.tsx
 * Added 2026-11-19 (build-connection-wizard part B). The Details tab's section for a SQL Server connection: the server, port,
 * database, encryption mode, read intent and query cost limit of the working revision, drawn from the SAME type schema as the
 * wizard (so a new engine field needs no change here) and read through the details API. A Draft revision can be edited and saved;
 * a revision that is submitted, Active or older is FROZEN with its approval and is shown read-only with the reason. The login is
 * not part of the details: it is picked by name in the wizard and its password stays in the vault. A change to the cost limit
 * (Off or Custom) is part of the revision, so the approver sees it and a second person approves it.
 */
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionTypeCard, RelationalDetails } from '@/shared/api/IConnectionWizardClient';
import type { ConnectionRevisionRecord } from '@/shared/api/IConnectorFrameworkClient';
import { Alert, Button, ReadOnlyNote } from '@/shared/ui';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { FailureAlert, describeFrameworkFailure, type FrameworkFailure } from './connectorDisplay';
import { Field } from './wizard/DetailsStep';
import { adapterFor } from './wizard/typeAdapters';
import { validateDetails, type DetailsValues } from './wizard/wizardModel';

/** What the section loads: the revision's details and the SQL Server type card (its schema). */
interface Loaded {
  details: RelationalDetails;
  card: ConnectionTypeCard;
}

/**
 * The SQL Server details form of the working revision.
 * @param props The connection id, the revision whose details are shown (the Draft, else the newest) and whether the user may manage connectors.
 * @returns Loading or error notices, or the schema-driven form with Save details when it can be edited.
 * @remarks
 * Steps:
 * 1. Load the revision's details and the SQL Server type card (for the schema) together.
 * 2. Draw the engine's fields (not the name, description or login) with the adapter's visibility and labels.
 * 3. A Draft with `connectors.manage` is editable; any other revision is read-only with the reason.
 * 4. Save details checks the form against the schema, then PUTs it; a 409 (no draft, frozen) or a 400 is worded.
 */
export function RelationalDetailsSection({ connectionId, revision, canManage }: { connectionId: string; revision: ConnectionRevisionRecord | undefined; canManage: boolean }) {
  const { connectionWizardClient } = useClients();
  const load = useHubLoad(async () => {
    if (!revision) return null;
    const [details, types] = await Promise.all([connectionWizardClient.getRelationalDetails(connectionId, revision.revisionId), connectionWizardClient.listTypes()]);
    return { details, card: types.find((t) => t.typeKey === 'sql-server') ?? null };
  }, [connectionWizardClient, connectionId, revision?.revisionId]);
  if (!revision) return <ReadOnlyNote>This connection has no revision yet.</ReadOnlyNote>;
  if (load.state.status !== 'ready') return <HubLoadNotice loading={load.state.status === 'loading'} error={load.state.status === 'error' ? load.state.error : null} noun="the connection details" onRetry={load.reload} />;
  const data = load.state.data;
  if (!data || !data.card) return <ReadOnlyNote>The details of this connection are not available.</ReadOnlyNote>;
  return <Form key={`${revision.revisionId}:${revision.rowVersion}`} connectionId={connectionId} revision={revision} canManage={canManage} loaded={{ details: data.details, card: data.card }} />;
}

/**
 * The form once the details and schema are loaded.
 * @param props The ids, the revision, the permission and the loaded details and card.
 * @returns The fields, the frozen or permission note and the save button.
 */
function Form({
  connectionId,
  revision,
  canManage,
  loaded,
}: {
  connectionId: string;
  revision: ConnectionRevisionRecord;
  canManage: boolean;
  loaded: Loaded;
}) {
  const { connectionWizardClient } = useClients();
  const adapter = adapterFor(loaded.card)!;
  const [values, setValues] = useState<DetailsValues>(adapter.fromDetails(loaded.details));
  const [saved, setSaved] = useState<string>(JSON.stringify(adapter.fromDetails(loaded.details)));
  const [showProblems, setShowProblems] = useState(false);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const fields = (loaded.card.formSchema?.fields ?? []).filter((f) => adapter.detailFieldNames.includes(f.name));
  const frozen = revision.status !== 'Draft';
  const editable = !frozen && canManage;
  const problems = validateDetails(fields, values, loaded.card);
  const dirty = JSON.stringify(values) !== saved;

  /** Saves the details of the Draft after checking the form. */
  async function save() {
    setShowProblems(true);
    if (Object.keys(problems).length > 0) return;
    setBusy(true);
    setFailure(null);
    setNotice(null);
    try {
      const result = await connectionWizardClient.putRelationalDetails(connectionId, adapter.toDetails(values));
      const next = adapter.fromDetails(result);
      setValues(next);
      setSaved(JSON.stringify(next));
      setNotice('Details saved. Run the test and discovery again if you changed the server or database.');
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'save these details'));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-label="Connection details" className="flex flex-col gap-3" data-testid="relational-details">
      <h3 className="font-display text-lg font-semibold text-ink">Connection details</h3>
      {frozen && (
        <ReadOnlyNote>{`These details belong to revision ${revision.revisionNumber}, which is ${revision.status}. They are frozen together with the revision and cannot be changed.`}</ReadOnlyNote>
      )}
      {!frozen && !canManage && <ReadOnlyNote>You can view these details, but changing them needs permission to manage connectors.</ReadOnlyNote>}
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        {fields
          .filter((f) => adapter.isFieldVisible(f.name, values))
          .map((f) => (
            <Field
              key={f.name}
              field={f}
              label={adapter.fieldLabel(f.name, f.label)}
              value={values[f.name] ?? ''}
              problem={showProblems ? problems[f.name] : undefined}
              scopes={null}
              disabled={!editable}
              onChange={(v) => setValues({ ...values, [f.name]: v })}
            />
          ))}
      </div>
      {editable && values.costGuardMode === 'Off' && (
        <Alert tone="warning" title="The query cost limit is off">
          Without the limit the platform will not refuse very expensive queries. The approver is shown this change and a second person must approve it.
        </Alert>
      )}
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
