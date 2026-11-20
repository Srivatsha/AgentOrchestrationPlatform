/**
 * File: ConnectionDetail.tsx
 * Added 2026-11-18 (build-connector-framework). One connection: its revisions with the ACTIVE one marked (the one tools
 * use), the working draft revision as a form (save draft), Activate (a second person: the server refuses the author with
 * code MAKER_CHECKER and the page says another person with publish rights must activate), Discard draft and Archive
 * (both confirmed), a rename of the name and description, and the Test connection panel. Security-relevant fields (base
 * URL, parameters, credential scope, record cap) change only through a revision, never through the rename. The credential
 * is shown and entered as a NAME only. Display text is plain text (C16). Part B: a SQL Server connection (type key `sql-server`)
 * shows its server, database and cost-limit details (editable on a Draft, frozen otherwise) in place of the base URL form, and its
 * Test tab runs the relational test job.
 */
import { useMemo, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionDetail as ConnectionDetailModel, ConnectionRevisionRecord } from '@/shared/api/IConnectorFrameworkClient';
import { Alert, Button, ReadOnlyNote, Tabs } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { ConnectionAdvancedTab, ConnectionToolsTab, ReadableItemsTab } from './ConnectionTabs';
import { ConnectionTestPanel } from './ConnectionTestPanel';
import { EmailIntakeTab } from './intake/EmailIntakeTab';
import { MailboxDetailsSection } from './MailboxDetailsSection';
import { RelationalDetailsSection } from './RelationalDetailsSection';
import { MailboxTestPanel } from './wizard/MailboxPanels';
import { RelationalTestPanel } from './wizard/RelationalTestPanel';
import { ConnectionTypeLabel, deriveType } from './connectionType';
import { ApprovalPanel } from './wizard/ApprovalPanel';
import { FailureAlert, FrameworkStatusChip, MAKER_CHECKER_REVISION_MESSAGE, describeFrameworkFailure, formatWhen, type FrameworkFailure } from './connectorDisplay';
import { formFromRevision, toRevisionInput, validateRevision, type RevisionFormValues } from './connectionForm';
import { readConnectionParameters } from './manifestForm';
import { RevisionFields } from './RevisionFields';
import { useConnectorAccess } from './useConnectorAccess';

/** A confirmation waiting for the user's answer. */
type Pending = 'discard' | 'archive' | 'activate';

/**
 * The connection detail page body.
 * @param props The connection to show, the back callback and the test poll interval (tests shorten it).
 * @returns Loading, error or forbidden notices, or the detail.
 * @remarks Steps: load the connection with its revisions; hold the notice and last failure so they survive the reload after a change; render the body keyed by what the server holds.
 */
export function ConnectionDetail({ connectionId, onBack, pollMs }: { connectionId: string; onBack(): void; pollMs?: number }) {
  const { connectionsClient } = useClients();
  const { state, reload } = useHubLoad(() => connectionsClient.getConnection(connectionId), [connectionsClient, connectionId]);
  const [notice, setNotice] = useState<string | null>(null);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={onBack}>
          Back to connections
        </Button>
      </div>
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="this connection" onRetry={reload} />
      {notice && <Alert tone="success">{notice}</Alert>}
      {failure && (
        <FailureAlert
          failure={failure}
          onReload={() => {
            setFailure(null);
            reload();
          }}
        />
      )}
      {state.status === 'ready' && (
        <Body
          key={`${state.data.connection.isArchived}:${state.data.connection.name}:${state.data.revisions.map((r) => `${r.revisionId}:${r.rowVersion}:${r.status}`).join('|')}`}
          detail={state.data}
          pollMs={pollMs}
          onChanged={(m) => {
            setFailure(null);
            setNotice(m);
            reload();
          }}
          onFailure={(f) => {
            setNotice(null);
            setFailure(f);
          }}
        />
      )}
    </div>
  );
}

/**
 * The loaded connection.
 * @param props The detail and the outcome callbacks.
 * @returns Header and rename, revisions table, working-copy form, confirmations and the test panel.
 * @remarks
 * Steps:
 * 1. The working copy is the Draft revision if there is one, else a copy of the Active (or newest) revision.
 * 2. Read the parameter schema from the definition's latest published manifest; if that cannot be read the stored parameter names are still shown.
 * 3. Save draft checks the form, then PUTs it. Activate needs a saved draft and a confirmation and sends that revision's row version.
 * 4. Discard and Archive each ask for confirmation first.
 */
function Body({ detail, onChanged, onFailure, pollMs }: { detail: ConnectionDetailModel; onChanged(message: string): void; onFailure(f: FrameworkFailure): void; pollMs?: number }) {
  const { connectionsClient, connectorDefinitionsClient, connectionWizardClient } = useClients();
  const access = useConnectorAccess();
  const { connection } = detail;
  const owned = connection.definitionOwned === true;
  const revisions = useMemo(() => [...detail.revisions].sort((a, b) => b.revisionNumber - a.revisionNumber), [detail.revisions]);
  const draft = revisions.find((r) => r.status === 'Draft');
  const active = revisions.find((r) => r.status === 'Active');
  const working: ConnectionRevisionRecord | undefined = draft ?? active ?? revisions[0];
  const initial = useMemo(() => formFromRevision(working), [working]);
  const [values, setValues] = useState<RevisionFormValues>(initial);
  const [name, setName] = useState(connection.name);
  const [description, setDescription] = useState(connection.description);
  const [pending, setPending] = useState<Pending | null>(null);
  const [showProblems, setShowProblems] = useState(false);
  const [busy, setBusy] = useState(false);
  const readOnly = !access.canManage || connection.isArchived;
  const relational = connection.typeKey === 'sql-server';
  const mailbox = connection.typeKey === 'mailbox';

  const schema = useHubLoad(async () => {
    const def = await connectorDefinitionsClient.getDefinition(connection.definitionId);
    const versionId = def.definition.latestPublishedVersionId;
    const parameters = versionId ? readConnectionParameters((await connectorDefinitionsClient.getVersion(versionId)).manifestJson) : [];
    return { parameters, type: deriveType(def.definition.engine, def.definition.provider) };
  }, [connectorDefinitionsClient, connection.definitionId]);
  const fields = schema.state.status === 'ready' ? schema.state.data.parameters : [];
  const connectionType = schema.state.status === 'ready' ? schema.state.data.type : null;
  const dirty = JSON.stringify(values) !== JSON.stringify(initial);
  const problems = validateRevision(values, fields);
  const renamed = name.trim() !== connection.name || description !== connection.description;

  /** Runs one action and reports the outcome. */
  async function run(action: () => Promise<unknown>, done: string, what: string, maker?: string) {
    setPending(null);
    setBusy(true);
    try {
      await action();
      onChanged(done);
    } catch (e) {
      onFailure(describeFrameworkFailure(e, what, maker));
    } finally {
      setBusy(false);
    }
  }

  /** Saves the draft revision after checking the form. */
  async function saveDraft() {
    setShowProblems(true);
    if (problems.length > 0) return;
    await run(() => connectionsClient.saveDraft(connection.connectionId, toRevisionInput(values, fields)), 'Draft revision saved.', 'save this draft');
  }

  const copy: Record<Pending, { title: string; label: string; tone: 'danger' | 'default'; body: string }> = {
    discard: { title: 'Discard draft', label: 'Discard draft', tone: 'danger', body: 'The draft revision is thrown away. The Active revision, if any, is not affected.' },
    archive: { title: 'Archive connection', label: 'Archive connection', tone: 'danger', body: 'Tools that use this connection stop running, and it cannot be used by new tools. This is a kill switch.' },
    activate: {
      title: `Activate revision ${draft?.revisionNumber ?? ''}`,
      label: 'Activate',
      tone: 'default',
      body: 'This revision becomes the one tools use, and the previous Active revision is superseded. Another person with publish rights must activate it; if you authored this revision the server refuses.',
    },
  };

  return (
    <div className="flex flex-col gap-6">
      <header className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h2 className="font-display text-xl font-semibold text-ink">{connection.name}</h2>
          {connection.description && <p className="whitespace-pre-wrap text-sm text-ink-soft">{connection.description}</p>}
          <dl className="mt-2 flex flex-wrap gap-x-6 gap-y-1 text-sm">
            {connectionType && (
              <div className="flex items-center gap-1">
                <dt className="text-ink-soft">Type</dt>
                <dd>
                  <ConnectionTypeLabel type={connectionType} />
                </dd>
              </div>
            )}
            <div className="flex gap-1">
              <dt className="text-ink-soft">Definition</dt>
              <dd className="font-mono">{connection.definitionKey}</dd>
            </div>
            <div className="flex items-center gap-1">
              <dt className="text-ink-soft">State</dt>
              <dd>
                <FrameworkStatusChip status={connection.isArchived ? 'Archived' : active ? 'Active' : 'Draft'} />
              </dd>
            </div>
          </dl>
        </div>
        {access.canManage && !connection.isArchived && (
          <Button variant="danger-text" disabled={busy} onClick={() => setPending('archive')}>
            Archive connection
          </Button>
        )}
      </header>

      {connection.isArchived && <ReadOnlyNote>This connection is archived. Tools that used it stopped running.</ReadOnlyNote>}
      {!connection.isArchived && !access.canManage && <ReadOnlyNote>You can view this connection, but changing it needs permission to manage connectors.</ReadOnlyNote>}
      {!connection.isArchived && !active && <Alert tone="warning" title="Not active yet">No revision is Active, so tools cannot use this connection. A second person with publish rights must activate the draft revision.</Alert>}

      <Tabs
        label="Connection sections"
        urlParam="ctab"
        tabs={
          mailbox
            ? [{ id: 'details', label: 'Details' }, { id: 'intake', label: 'Email intake' }, { id: 'test', label: 'Test' }, { id: 'advanced', label: 'Advanced' }]
            : [{ id: 'details', label: 'Details' }, { id: 'items', label: 'Readable items' }, { id: 'tools', label: 'Tools' }, { id: 'test', label: 'Test' }, { id: 'advanced', label: 'Advanced' }]
        }
      >
        {(tab) => (
          <div className="mt-4 flex flex-col gap-6">
            {tab === 'items' && <ReadableItemsTab connection={connection} />}
            {tab === 'tools' && <ConnectionToolsTab connection={connection} />}
            {tab === 'intake' && <EmailIntakeTab connection={connection} isActive={active !== undefined} />}
            {tab === 'test' && !connection.isArchived && mailbox && (
              <section aria-label="Test connection" className="flex flex-col gap-3">
                <h3 className="font-display text-lg font-semibold text-ink">Test connection</h3>
                <MailboxTestPanel connectionId={connection.connectionId} pollMs={pollMs} canRun={access.canManage} scopeName={working?.credentialScopeName} intro="The Runner signs in with the vault-held login over TLS, opens the inbox and reports in plain words what the server supports. No message is read. It tests the draft, else the active revision." />
              </section>
            )}
            {tab === 'test' && !connection.isArchived && relational && (
              <section aria-label="Test connection" className="flex flex-col gap-3">
                <h3 className="font-display text-lg font-semibold text-ink">Test connection</h3>
                <RelationalTestPanel connectionId={connection.connectionId} pollMs={pollMs} canRun={access.canManage} scopeName={working?.credentialScopeName} intro="The Runner connects once with the vault-held login, checks the database and reports in plain words whether the login can write. It tests the draft, else the active revision." />
              </section>
            )}
            {tab === 'test' && !connection.isArchived && !relational && !mailbox && <ConnectionTestPanel connectionId={connection.connectionId} revisions={revisions} pollMs={pollMs} />}
            {tab === 'test' && connection.isArchived && <ReadOnlyNote>An archived connection cannot be tested.</ReadOnlyNote>}
            {tab === 'advanced' && <ConnectionAdvancedTab connection={connection} />}
            {tab === 'details' && (
              <>
                {owned && <ApprovalPanel connectionId={connection.connectionId} onChanged={() => onChanged('Approval updated.')} />}
      {!readOnly && (
        <section aria-label="Name and description" className="flex flex-col gap-3">
          <h3 className="font-display text-lg font-semibold text-ink">Name and description</h3>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <div>
              <label className="field-label" htmlFor="conn-name">
                Name
              </label>
              <input id="conn-name" className="field-input" maxLength={200} value={name} onChange={(e) => setName(e.target.value)} />
            </div>
            <div>
              <label className="field-label" htmlFor="conn-desc">
                Description
              </label>
              <input id="conn-desc" className="field-input" maxLength={2000} value={description} onChange={(e) => setDescription(e.target.value)} />
            </div>
          </div>
          <div>
            <Button disabled={busy || !renamed || name.trim() === ''} onClick={() => void run(() => connectionsClient.updateConnection(connection.connectionId, { name: name.trim(), description }), 'Name saved.', 'rename this connection')}>
              Save name
            </Button>
            <span className="ml-2 text-xs text-ink-muted">Renaming never changes the base URL, parameters, credential scope or cap: those change only through a revision.</span>
          </div>
        </section>
      )}

      <section aria-label="Working copy" className="flex flex-col gap-3">
        <h3 className="font-display text-lg font-semibold text-ink">{draft ? `Draft revision ${draft.revisionNumber}` : working ? `Next draft (copy of revision ${working.revisionNumber})` : 'First draft'}</h3>
        {!draft && working && !readOnly && <p className="text-sm text-ink-soft">{`Revision ${working.revisionNumber} is ${working.status}. Saving starts a new draft from these values.`}</p>}
        <HubLoadNotice loading={schema.state.status === 'loading'} error={schema.state.status === 'error' ? schema.state.error : null} noun="the definition's parameters" onRetry={schema.reload} />
        {mailbox ? (
          <MailboxDetailsSection connectionId={connection.connectionId} revision={working} canManage={access.canManage && !connection.isArchived} />
        ) : relational ? (
          <RelationalDetailsSection connectionId={connection.connectionId} connectionName={connection.name} connectionDescription={connection.description} onNewDraft={onChanged} revision={working} canManage={access.canManage && !connection.isArchived} />
        ) : (
          <RevisionFields values={values} schemaFields={fields} onChange={setValues} disabled={readOnly} />
        )}
        {!relational && !mailbox && showProblems && problems.length > 0 && (
          <Alert tone="warning" title="Fix these first">
            <ul className="list-disc pl-5">
              {problems.map((p) => (
                <li key={p}>{p}</li>
              ))}
            </ul>
          </Alert>
        )}
        {(!readOnly || (access.canPublish && !connection.isArchived)) && (
          <div className="flex flex-wrap items-center gap-2">
            {!readOnly && !relational && !mailbox && (
              <Button variant="primary" disabled={busy || !dirty} onClick={() => void saveDraft()}>
                Save draft revision
              </Button>
            )}
            {!readOnly && draft && (
              <Button variant="danger-text" disabled={busy} onClick={() => setPending('discard')}>
                Discard draft
              </Button>
            )}
            {owned && access.canManage && draft && !connection.isArchived && (
              <Button variant="primary" disabled={busy || dirty} onClick={() => void run(() => connectionWizardClient.submit(connection.connectionId), 'Submitted for approval. A second person with publish rights must approve it.', 'submit this connection')}>
                Submit for approval
              </Button>
            )}
            {access.canPublish && !connection.isArchived && !owned && (
              <Button disabled={busy || !draft || dirty} onClick={() => setPending('activate')}>
                {draft ? `Activate revision ${draft.revisionNumber}` : 'Activate'}
              </Button>
            )}
            {access.canPublish && draft && dirty && <span className="text-xs text-ink-muted">Save your changes first: you activate exactly what was saved.</span>}
            {access.canPublish && !draft && <span className="text-xs text-ink-muted">There is no draft to activate.</span>}
          </div>
        )}
      </section>

      <section aria-label="Revisions" className="flex flex-col gap-3">
        <h3 className="font-display text-lg font-semibold text-ink">Revisions</h3>
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Revisions of this connection</caption>
            <thead>
              <tr>
                <th scope="col">Revision</th>
                <th scope="col">Status</th>
                <th scope="col">Base URL</th>
                <th scope="col">Credential scope</th>
                <th scope="col">Max records</th>
                <th scope="col">Saved</th>
                <th scope="col">Activated</th>
              </tr>
            </thead>
            <tbody>
              {revisions.map((r) => (
                <tr key={r.revisionId} data-testid={`revision-${r.revisionNumber}`} data-active={r.status === 'Active' ? 'true' : undefined}>
                  <td className="tabular-nums">{`#${r.revisionNumber}`}</td>
                  <td>
                    <FrameworkStatusChip status={r.status} />
                    {r.status === 'Active' && <span className="block text-xs text-ink-muted">In use by tools</span>}
                  </td>
                  <td className="font-mono text-xs">{r.baseUrl}</td>
                  <td className="font-mono text-xs">{r.credentialScopeName ?? <span className="font-sans text-ink-muted">None</span>}</td>
                  <td className="tabular-nums">{r.maxRecordsPerCall.toLocaleString()}</td>
                  <td>{formatWhen(r.authoredAt)}</td>
                  <td>{formatWhen(r.activatedAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>

              </>
            )}
          </div>
        )}
      </Tabs>

      {pending && (
        <ConfirmDialog
          title={copy[pending].title}
          confirmLabel={copy[pending].label}
          tone={copy[pending].tone}
          busy={busy}
          onCancel={() => setPending(null)}
          onConfirm={() => {
            if (pending === 'discard') void run(() => connectionsClient.discardDraft(connection.connectionId), 'Draft discarded.', 'discard this draft');
            else if (pending === 'archive') void run(() => connectionsClient.archiveConnection(connection.connectionId), 'Connection archived.', 'archive this connection');
            else if (draft) void run(() => connectionsClient.activateRevision(draft.revisionId, draft.rowVersion), `Revision ${draft.revisionNumber} is active. Tools can now use it.`, 'activate this revision', MAKER_CHECKER_REVISION_MESSAGE);
          }}
        >
          {copy[pending].body}
        </ConfirmDialog>
      )}
    </div>
  );
}
