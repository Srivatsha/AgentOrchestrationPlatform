/**
 * File: RelationalDetailsSection.tsx
 * Added 2026-11-19 (build-connection-wizard part B). The Details tab's section for a SQL Server connection: the server, port,
 * database, encryption mode, read intent and query cost limit of the working revision, drawn from the SAME type schema as the
 * wizard (so a new engine field needs no change here) and read through the details API. A Draft revision can be edited and saved;
 * a revision that is submitted, Active or older is FROZEN with its approval and is shown read-only with the reason. The login is
 * not part of the details: it is picked by name in the wizard and its password stays in the vault. A change to the cost limit
 * (Off or Custom) is part of the revision, so the approver sees it and a second person approves it.
 * Revision 2: on an Active connection with no Draft, "Edit (new draft)" lets a user with `connectors.manage` change the details AND
 * the login (scope name) and saves them through the wizard save, which starts the next Draft revision with its own details; the
 * Active revision is untouched and the Draft then follows the normal path (details API, test, approval). A login with no allowed hosts
 * is warned about before saving (the server refuses every use of it), and a save while a test or discovery is running is worded.
 */
import { useState } from 'react';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionTypeCard, RelationalDetails } from '@/shared/api/IConnectionWizardClient';
import type { ConnectionRevisionRecord } from '@/shared/api/IConnectorFrameworkClient';
import { Alert, Button, ReadOnlyNote } from '@/shared/ui';
import type { CredentialScope } from '@/shared/api/IConnectionWizardClient';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { FailureAlert, describeFrameworkFailure, type FrameworkFailure } from './connectorDisplay';
import { Field } from './wizard/DetailsStep';
import { adapterFor } from './wizard/typeAdapters';
import { noAllowedHostsWarning, validateDetails, type DetailsValues } from './wizard/wizardModel';

/** What the section loads: the revision's details and the SQL Server type card (its schema). */
interface Loaded {
  details: RelationalDetails;
  card: ConnectionTypeCard;
}

/**
 * The SQL Server details form of the working revision.
 * @param props The connection id and its name and description (sent unchanged with a new-draft save), the revision whose details are shown (the Draft, else the newest), whether the user may manage connectors, and a callback after a new draft was saved.
 * @returns Loading or error notices, or the schema-driven form with Save details when it can be edited.
 * @remarks
 * Steps:
 * 1. Load the revision's details and the SQL Server type card (for the schema) together.
 * 2. Draw the engine's fields (not the name, description or login) with the adapter's visibility and labels.
 * 3. A Draft with `connectors.manage` is editable; any other revision is read-only with the reason.
 * 4. Save details checks the form against the schema, then PUTs it; a 409 (no draft, frozen) or a 400 is worded.
 */
export function RelationalDetailsSection({
  connectionId,
  connectionName,
  connectionDescription,
  revision,
  canManage,
  onNewDraft,
}: {
  connectionId: string;
  connectionName: string;
  connectionDescription: string;
  revision: ConnectionRevisionRecord | undefined;
  canManage: boolean;
  onNewDraft?(message: string): void;
}) {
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
  return <Form key={`${revision.revisionId}:${revision.rowVersion}`} connectionId={connectionId} connectionName={connectionName} connectionDescription={connectionDescription} revision={revision} canManage={canManage} loaded={{ details: data.details, card: data.card }} onNewDraft={onNewDraft} />;
}

/**
 * The form once the details and schema are loaded.
 * @param props The ids, the connection's name and description, the revision, the permission, the loaded details and card, and the new-draft callback.
 * @returns The fields, the frozen or permission note, the save button (Draft) or the Edit (new draft) flow (Active).
 * @remarks Steps: a Draft saves through the details API; an Active revision offers Edit (new draft), which unlocks the fields and a login picker and saves through the wizard save (the server creates the next Draft); the picked login's warning (no allowed hosts) shows before saving.
 */
function Form({
  connectionId,
  connectionName,
  connectionDescription,
  revision,
  canManage,
  loaded,
  onNewDraft,
}: {
  connectionId: string;
  connectionName: string;
  connectionDescription: string;
  revision: ConnectionRevisionRecord;
  canManage: boolean;
  loaded: Loaded;
  onNewDraft?(message: string): void;
}) {
  const { connectionWizardClient, credentialScopesClient } = useClients();
  const canHosts = useHasPermission(PERMISSIONS.credentialsHostsManage);
  const [editing, setEditing] = useState(false);
  const [scopeName, setScopeName] = useState(revision.credentialScopeName ?? '');
  const [scopes, setScopes] = useState<CredentialScope[] | null | 'loading'>('loading');
  const adapter = adapterFor(loaded.card)!;
  const [values, setValues] = useState<DetailsValues>(adapter.fromDetails(loaded.details));
  const [saved, setSaved] = useState<string>(JSON.stringify(adapter.fromDetails(loaded.details)));
  const [showProblems, setShowProblems] = useState(false);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const fields = (loaded.card.formSchema?.fields ?? []).filter((f) => adapter.detailFieldNames.includes(f.name));
  const frozen = revision.status !== 'Draft';
  const canStartDraft = revision.status === 'Active' && canManage;
  const editable = (!frozen || editing) && canManage;
  const scopeField = (loaded.card.formSchema?.fields ?? []).find((f) => f.type === 'credential-scope');
  const pickedScope = scopes !== 'loading' && scopes !== null ? scopes.find((s) => s.scopeName === scopeName) : undefined;
  const problems = validateDetails(fields, values, loaded.card);
  const dirty = JSON.stringify(values) !== saved || (editing && scopeName !== (revision.credentialScopeName ?? ''));

  /** Starts the new-draft edit and loads the Relational logins for the picker (a user who cannot read them gets a text box). */
  function startEditing() {
    setEditing(true);
    setNotice(null);
    setFailure(null);
    credentialScopesClient
      .list('Relational')
      .then((list) => setScopes(list))
      .catch(() => setScopes(null));
  }

  /** Leaves the new-draft edit and puts back the saved values. */
  function cancelEditing() {
    setEditing(false);
    setValues(adapter.fromDetails(loaded.details));
    setScopeName(revision.credentialScopeName ?? '');
    setShowProblems(false);
    setFailure(null);
  }

  /**
   * Saves the edited details and login as the next Draft revision of an Active connection.
   * @remarks Steps: check the form; send the wizard save for this connection with the type, the unchanged name and description, the login and the details; on success tell the page so it shows the new Draft; a refusal (a test running, a frozen revision, a login that may not be used) is worded.
   */
  async function saveNewDraft() {
    setShowProblems(true);
    if (Object.keys(problems).length > 0) return;
    setBusy(true);
    setFailure(null);
    try {
      await connectionWizardClient.update(connectionId, {
        typeKey: 'sql-server',
        name: connectionName,
        description: connectionDescription,
        credentialTargetType: scopeName.trim() ? 'Relational' : null,
        credentialScopeName: scopeName.trim() || null,
        relational: adapter.toDetails(values),
      });
      setEditing(false);
      onNewDraft?.('A new draft was saved. The active revision is unchanged. Test the draft, then submit it for approval.');
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'save a new draft'));
    } finally {
      setBusy(false);
    }
  }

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
      {frozen && !editing && (
        <ReadOnlyNote>{`These details belong to revision ${revision.revisionNumber}, which is ${revision.status}. They are frozen together with the revision and cannot be changed.`}</ReadOnlyNote>
      )}
      {!frozen && !canManage && <ReadOnlyNote>You can view these details, but changing them needs permission to manage connectors.</ReadOnlyNote>}
      {canStartDraft && !editing && (
        <p className="text-sm text-ink-soft">This revision is live. To change it, start a new draft; the live revision keeps running until a second person approves the draft.</p>
      )}
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        {editing && scopeField && (
          <Field
            field={scopeField}
            label="Database login"
            noScopeLabel="None (choose a login before Test)"
            value={scopeName}
            scopes={scopes === 'loading' ? [] : scopes}
            onChange={setScopeName}
          />
        )}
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
      {editing && pickedScope && !pickedScope.isBound && (
        <Alert tone="warning" title="No allowed hosts set for this login">
          {pickedScope.warning ?? noAllowedHostsWarning(pickedScope.scopeName, true)}
          {canHosts ? ' You can add and approve a host on the Allowed hosts screen.' : ''}
        </Alert>
      )}
      {notice && <Alert tone="success">{notice}</Alert>}
      {failure && <FailureAlert failure={failure} />}
      {editable && !editing && (
        <div>
          <Button variant="primary" disabled={busy || !dirty} onClick={() => void save()}>
            Save details
          </Button>
        </div>
      )}
      {editing && (
        <div className="flex flex-wrap gap-2">
          <Button variant="primary" disabled={busy || !dirty} onClick={() => void saveNewDraft()}>
            Save as new draft
          </Button>
          <Button variant="ghost" disabled={busy} onClick={cancelEditing}>
            Cancel
          </Button>
        </div>
      )}
      {canStartDraft && !editing && (
        <div>
          <Button variant="secondary" onClick={startEditing}>
            Edit (new draft)
          </Button>
        </div>
      )}
    </section>
  );
}
