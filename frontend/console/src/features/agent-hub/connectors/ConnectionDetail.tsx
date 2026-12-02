/**
 * File: ConnectionDetail.tsx
 * Updated 2026-11-25 (build-setup-getting-started): the page lives on Configure > Connections; the breadcrumb is one link (Connections) plus the connection's name, not the Agent Hub / Connectors / Connections trio.
 * Added 2026-11-18 (build-connector-framework). One connection: its revisions with the ACTIVE one marked (the one tools
 * use), the working draft revision as a form (save draft), Activate (a second person: the server refuses the author with
 * code MAKER_CHECKER and the page says another person with publish rights must activate), Discard draft and Archive
 * (both confirmed), a rename of the name and description, and the Test connection panel. Security-relevant fields (base
 * URL, parameters, credential scope, record cap) change only through a revision, never through the rename. The credential
 * is shown and entered as a NAME only. Display text is plain text (C16). Part B: a SQL Server connection (type key `sql-server`)
 * shows its server, database and cost-limit details (editable on a Draft, frozen otherwise) in place of the base URL form, and its
 * Test tab runs the relational test job.
 * Updated 2026-11-20 (build-console-polish): ONE status line (which version tools use, a saved draft waiting for a second person,
 * unsaved edits), short cards for name and settings, a sticky Save draft / Discard / Submit / Activate bar whose buttons say why
 * they are unavailable, and the version table collapsed. The page says "version" for what the server calls a revision.
 * Approval, activation, discard and archive confirmations and every permission check are unchanged.
 * Updated 2026-11-20 (build-console-polish part 2a): the connection is a page of its own on the shared DetailPageLayout (breadcrumb, white header
 * with the title, a status chip, a one-line subtitle and Archive / Discard / Save draft / Submit or Activate at the top right, the section tabs as
 * underline tabs attached to the header, one quiet info line, and a Details card). The floating action bar is gone. Presentational only: the
 * handlers, permission checks, confirmations and the sections inside each tab are as before.
 * Updated 2026-11-20 (polish part 2b): a Draft the wizard owns gets "Continue setup" (reopens the wizard at Discover); a relational draft with only
 * the pending_discovery placeholder cannot be submitted (the button says why and a warning links to Discover).
 * Updated 2026-11-25 (build-setup-getting-started): the separate "Submit for approval to test" label is gone; the Test tab's Run test submits a login-bearing Draft first
 * (`ensureSubmitted`, the same submit route as the header button, via `useBeforeRun`) and shows the one-line EarlySubmitNote.
 * Updated 2026-11-25 (build-destination-simplification): that Draft CAN be submitted early ("Submit for approval to test") so its login can be tested and
 * discovered; the approval is refused until tables are chosen, and the approval panel shows "Waiting for Discover" with Approve disabled.
 * Updated 2026-11-26 (build-project-connections A8): a "Projects (N)" tab (for people who manage or publish connectors) lists the projects linked to this connection, the login each
 * signs in with and the approval state; its links load here so the tab can show the count.
 * Updated 2026-11-26 (build-project-connections revision 3, R3-A): ONE flat row of tabs like a project page. Relational, Browser and HTTP: Settings, Readable items, Tools, Projects (N), Approval,
 * Test, History, Advanced; mailbox: Settings, Email intake, Projects, Approval, Test, History, Advanced. Settings holds the name and description (Save name) and "Where it connects"; Approval (only
 * when the definition is owned) holds the approval panel; History is the version table as a plain tab; the old `?ctab=details` value opens Settings. The Details card gains "Used by" tools and projects
 * and its "Version history" link opens the History tab. Visibility rules, handlers and confirmations are unchanged.
 * Updated 2026-11-27 (build-project-connections-b, B4): a relational connection's "Readable items" tab becomes "Data (N)" (tables, views and queries, the query editor, Add tables, Make a tool);
 * Make a tool opens the Tools tab with that one item ticked. HTTP and Browser keep Readable items; the old `?ctab=items` value opens Data on a relational connection.
 */
import { useMemo, useRef, useState, type ReactNode } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionDetail as ConnectionDetailModel, ConnectionRevisionRecord } from '@/shared/api/IConnectorFrameworkClient';
import { Alert, Breadcrumbs, Button, DetailPageLayout, DetailsCard, GuardedButton, ReadOnlyNote, Section, publishBlockedReason, saveBlockedReason, type BreadcrumbItem, type TabDef } from '@/shared/ui';
import { connectionChip, connectionStatus } from './connectionStatus';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { DataTab, useDataItems } from './data/DataTab';
import { ConnectionAdvancedTab, ConnectionToolsTab, ReadableItemsTab, useDefinitionItems } from './ConnectionTabs';
import { CHOOSE_ITEM_MESSAGE, hasRealReadableItem } from './wizard/wizardModel';
import { ConnectionTestPanel } from './ConnectionTestPanel';
import { EmailIntakeTab } from './intake/EmailIntakeTab';
import { ProjectLinksTab, useConnectionLinks } from './links/ProjectLinksTab';
import { MailboxDetailsSection } from './MailboxDetailsSection';
import { RelationalDetailsSection } from './RelationalDetailsSection';
import { MailboxTestPanel } from './wizard/MailboxPanels';
import { RelationalTestPanel } from './wizard/RelationalTestPanel';
import { ConnectionTypeLabel, deriveType } from './connectionType';
import { ApprovalPanel } from './wizard/ApprovalPanel';
import { BrowserTestPanel } from './wizard/BrowserTestPanel';
import { loginReplacedText } from './wizard/loginMessages';
import { EarlySubmitNote } from './wizard/EarlySubmit';
import { FailureAlert, FrameworkStatusChip, MAKER_CHECKER_REVISION_MESSAGE, describeFrameworkFailure, formatWhen, type FrameworkFailure } from './connectorDisplay';
import { formFromRevision, toRevisionInput, validateRevision, type RevisionFormValues } from './connectionForm';
import { readConnectionParameters } from './manifestForm';
import { RevisionFields } from './RevisionFields';
import { useConnectorAccess } from './useConnectorAccess';

/** A confirmation waiting for the user's answer. */
type Pending = 'discard' | 'archive' | 'activate';

/** The linked breadcrumb step: Connections (Configure > Connections), then the connection's own name as the current page. It drops the opened connection and its tab from the URL, keeping the project scope. One trail only (the earlier Agent Hub / Connectors / Connections trio repeated the same link). */
function connectionCrumbs(params: URLSearchParams): BreadcrumbItem[] {
  const next = new URLSearchParams(params);
  for (const k of ['connection', 'ctab', 'section', 'connector', 'definition', 'add']) next.delete(k);
  return [{ label: 'Connections', to: { pathname: '/connections', search: next.toString() ? `?${next.toString()}` : '' } }];
}

/**
 * The connection detail page: it IS the page while a connection is open (no hub chrome above it).
 * @param props The connection to show and the test poll interval (tests shorten it). `onBack` is accepted for the hub's contract; going back is the breadcrumb's links.
 * @returns Loading, error or forbidden notices under a breadcrumb, or the full page.
 * @remarks Steps: load the connection with its revisions; hold the notice and last failure so they survive the reload after a change; keep the previous snapshot on screen while a reload runs; render the body keyed by what the server holds.
 */
export function ConnectionDetail({ connectionId, pollMs }: { connectionId: string; onBack?(): void; pollMs?: number }) {
  const { connectionsClient } = useClients();
  const { state, reload } = useHubLoad(() => connectionsClient.getConnection(connectionId), [connectionsClient, connectionId]);
  const [params] = useSearchParams();
  const [notice, setNotice] = useState<string | null>(null);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const lastData = useRef<ConnectionDetailModel | null>(null);
  const notices = (
    <>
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
    </>
  );
  const data = state.status === 'ready' ? state.data : state.status === 'loading' && lastData.current?.connection.connectionId === connectionId ? lastData.current : null;
  lastData.current = data;
  if (!data) {
    return (
      <div className="flex flex-col gap-4">
        <Breadcrumbs items={connectionCrumbs(params)} />
        {notices}
        <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="this connection" onRetry={reload} />
      </div>
    );
  }
  return (
    <Body
      key={`${data.connection.isArchived}:${data.connection.name}:${data.revisions.map((r) => `${r.revisionId}:${r.rowVersion}:${r.status}`).join('|')}`}
      detail={data}
      notices={notices}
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
  );
}

/**
 * The loaded connection.
 * @param props The detail and the outcome callbacks.
 * @returns The shared detail layout: header with actions and tabs, the selected section, the Details card, and the confirmations.
 * @remarks
 * Steps:
 * 1. The working copy is the Draft revision if there is one, else a copy of the Active (or newest) revision.
 * 2. Read the parameter schema from the definition's latest published manifest; if that cannot be read the stored parameter names are still shown.
 * 3. Save draft checks the form, then PUTs it. Activate needs a saved draft and a confirmation and sends that revision's row version.
 * 4. Discard and Archive each ask for confirmation first.
 */
function Body({ detail, notices, onChanged, onFailure, pollMs }: { detail: ConnectionDetailModel; notices: ReactNode; onChanged(message: string): void; onFailure(f: FrameworkFailure): void; pollMs?: number }) {
  const [params, setParams] = useSearchParams();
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
  const [saving, setSaving] = useState(false);
  const readOnly = !access.canManage || connection.isArchived;
  const relational = connection.typeKey === 'sql-server';
  const mailbox = connection.typeKey === 'mailbox';
  const browser = connection.typeKey === 'browser';

  const schema = useHubLoad(async () => {
    const def = await connectorDefinitionsClient.getDefinition(connection.definitionId);
    const versionId = def.definition.latestPublishedVersionId;
    const parameters = versionId ? readConnectionParameters((await connectorDefinitionsClient.getVersion(versionId)).manifestJson) : [];
    return { parameters, type: deriveType(def.definition.engine, def.definition.provider) };
  }, [connectorDefinitionsClient, connection.definitionId]);
  const fields = schema.state.status === 'ready' ? schema.state.data.parameters : [];
  const connectionType = schema.state.status === 'ready' ? schema.state.data.type : null;
  const items = useDefinitionItems(connection.definitionId);
  /** The Data tab's items (relational only), loaded here so the tab label can show the count. */
  const dataItems = useDataItems(connection.connectionId, relational);
  /** The item Make a tool was chosen on; the Tools tab opens with only that one ticked. */
  const [toolKey, setToolKey] = useState<string | null>(null);
  /** A relational draft whose only readable item is the pending_discovery placeholder cannot be submitted. */
  const needsItem = relational && owned && draft !== undefined && items.state.status === 'ready' && !hasRealReadableItem(items.state.data.rows.map((r) => r.key));
  /** Reopens this draft in the wizard at the Discover step (the wizard resumes from the saved draft). */
  function openWizard() {
    const next = new URLSearchParams(params);
    next.delete('connection');
    next.delete('ctab');
    next.set('add', '1');
    next.set('resume', connection.connectionId);
    setParams(next);
  }
  const canContinue = owned && !readOnly && draft !== undefined;
  /** The Projects tab is for people who manage or publish connectors (the server answers 404 to anyone else), once the connection has been approved (or archived). */
  const showProjects = (access.canManage || access.canPublish) && (active !== undefined || connection.isArchived);
  const links = useConnectionLinks(connection.connectionId, showProjects);
  const dataLabel = dataItems.state.status === 'ready' && dataItems.state.data ? `Data (${dataItems.state.data.items.length})` : 'Data';
  const projectsLabel = links.state.status === 'ready' ? `Projects (${links.state.data.length})` : 'Projects';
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

  const submittedEarly = useRef(false);
  /** The login-bearing Draft of an owned connection the caller may submit: the only case where Test submits first. */
  const earlySubmitScope = owned && access.canManage && !connection.isArchived && draft !== undefined && (draft.credentialScopeName ?? '').trim() !== '' ? draft.credentialScopeName!.trim() : null;
  /**
   * Records the early submission before a Test (the same call as the header Submit, POST api/v1/connections/{id}/submit).
   * @returns null when the test may run; the worded refusal when the submit failed.
   * @remarks Steps: no login-bearing owned Draft or already submitted here means nothing to do; submit the saved Draft; submitting again replaces the caller's own waiting submission on the server, and a 409 SUBMISSION_ALREADY_PENDING (someone else's) is shown with the server's message; any failure is worded and the test does not start. The page does not know `credentialApprovedForDestination` (that comes from a save), so the server's own Option 2 rule decides at the Broker.
   */
  async function ensureSubmitted(): Promise<FrameworkFailure | null> {
    if (earlySubmitScope === null || submittedEarly.current) return null;
    try {
      await connectionWizardClient.submit(connection.connectionId);
      submittedEarly.current = true;
      return null;
    } catch (e) {
      return describeFrameworkFailure(e, 'submit this connection');
    }
  }
  const beforeRun = earlySubmitScope !== null && !dirty ? ensureSubmitted : undefined;

  /** Saves the draft revision after checking the form. */
  async function saveDraft() {
    setShowProblems(true);
    if (problems.length > 0) return;
    setSaving(true);
    try {
      await run(() => connectionsClient.saveDraft(connection.connectionId, toRevisionInput(values, fields)), 'Draft saved.', 'save this draft');
    } finally {
      setSaving(false);
    }
  }

  const copy: Record<Pending, { title: string; label: string; tone: 'danger' | 'default'; body: string }> = {
    discard: { title: 'Discard draft', label: 'Discard draft', tone: 'danger', body: 'The draft is thrown away. The version tools use now, if any, is not affected.' },
    archive: { title: 'Archive connection', label: 'Archive connection', tone: 'danger', body: 'Tools that use this connection stop running, and it cannot be used by new tools. This is a kill switch.' },
    activate: {
      title: `Activate version ${draft?.revisionNumber ?? ''}`,
      label: 'Activate',
      tone: 'default',
      body: 'This version becomes the one tools use, and the previous one is replaced. Another person with publish rights must activate it, unless your tenant does not require a second person.',
    },
  };

  const status = connectionStatus({ active: active?.revisionNumber ?? null, draft: draft?.revisionNumber ?? null, dirty, archived: connection.isArchived, canEdit: !readOnly, owned });
  const chip = connectionChip({ active: active?.revisionNumber ?? null, draft: draft?.revisionNumber ?? null, dirty: dirty && !readOnly, archived: connection.isArchived, owned });

  const projectsTab: TabDef[] = showProjects ? [{ id: 'projects', label: projectsLabel }] : [];
  const approvalTab: TabDef[] = owned ? [{ id: 'approval', label: 'Approval' }] : [];
  const tail: TabDef[] = [...approvalTab, { id: 'test', label: 'Test' }, { id: 'history', label: 'History' }, { id: 'advanced', label: 'Advanced' }];
  const tabs: TabDef[] = mailbox
    ? [{ id: 'settings', label: 'Settings' }, { id: 'intake', label: 'Email intake' }, ...projectsTab, ...tail]
    : [{ id: 'settings', label: 'Settings' }, relational ? { id: 'data', label: dataLabel } : { id: 'items', label: 'Readable items' }, { id: 'tools', label: 'Tools' }, ...projectsTab, ...tail];
  /** The selected section lives in the URL (`?ctab=`) so a refresh or a shared link reopens it; the old `details` value and an unknown value mean Settings. */
  const rawParam = params.get('ctab');
  const raw = relational && rawParam === 'items' ? 'data' : rawParam;
  const tab = tabs.some((t) => t.id === raw) ? (raw as string) : 'settings';
  /** Opens the Tools tab with only the given item ticked (Make a tool on the Data tab). */
  function makeTool(key: string) {
    setToolKey(key);
    selectTab('tools');
  }
  /** Selects a section, replacing the history entry and keeping every other parameter. */
  function selectTab(id: string) {
    const next = new URLSearchParams(params);
    next.set('ctab', id);
    setParams(next, { replace: true });
  }

  let infoText: string;
  if (connection.isArchived) infoText = 'This connection is archived. Tools that used it stopped running.';
  else if (!access.canManage) infoText = 'You can view this connection, but changing it needs permission to manage connectors.';
  else infoText = status.text;
  const subtitle = [connection.description.replace(/\s+/g, ' ').trim() || null, connectionType?.name ?? null].filter(Boolean).join(' · ');

  /** Whether any header action applies to this caller and state (the group is left out when none does). */
  const hasActions = !connection.isArchived && (access.canManage || access.canPublish);
  const actions = (
    <>
      {access.canManage && !connection.isArchived && (
        <GuardedButton variant="danger-text" reasonDisplay="hidden" disabled={busy} onClick={() => setPending('archive')}>
          Archive connection
        </GuardedButton>
      )}
      {!readOnly && draft && (
        <GuardedButton variant="danger-text" reasonDisplay="hidden" disabled={busy} onClick={() => setPending('discard')}>
          Discard draft
        </GuardedButton>
      )}
      {canContinue && (
        <GuardedButton variant="secondary" reasonDisplay="hidden" disabled={busy} onClick={openWizard}>
          Continue setup
        </GuardedButton>
      )}
      {!readOnly && !relational && !mailbox && (
        <GuardedButton variant="secondary" reasonDisplay="hidden" busy={saving} busyLabel="Saving..." disabled={busy} disabledReason={saveBlockedReason(dirty)} onClick={() => void saveDraft()}>
          Save draft
        </GuardedButton>
      )}
      {owned && access.canManage && draft && !connection.isArchived && (
        <GuardedButton variant="primary" reasonDisplay="hidden" disabled={busy} disabledReason={dirty ? 'Save your changes first: you submit exactly what was saved' : null} onClick={() => void run(() => connectionWizardClient.submit(connection.connectionId), 'Submitted for approval. A second person with publish rights must approve it.', 'submit this connection')}>
          Submit for approval
        </GuardedButton>
      )}
      {access.canPublish && !connection.isArchived && !owned && (
        <GuardedButton variant="primary" reasonDisplay="hidden" disabled={busy} disabledReason={publishBlockedReason(draft !== undefined, dirty, 'activate')} onClick={() => setPending('activate')}>
          {draft ? `Activate version ${draft.revisionNumber}` : 'Activate'}
        </GuardedButton>
      )}
    </>
  );

  const dialog = (
    <>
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
            else if (draft) void run(() => connectionsClient.activateRevision(draft.revisionId, draft.rowVersion), `Version ${draft.revisionNumber} is active. Tools can now use it.`, 'activate this version', MAKER_CHECKER_REVISION_MESSAGE);
          }}
        >
          {copy[pending].body}
        </ConfirmDialog>
      )}
    </>
  );

  const toolWords = connection.toolCount !== undefined ? `${connection.toolCount} ${connection.toolCount === 1 ? 'tool' : 'tools'}` : null;
  const projectWords = links.state.status === 'ready' ? `${links.state.data.length} ${links.state.data.length === 1 ? 'project' : 'projects'}` : null;
  /** The "Used by" line: tools, and projects once the links are known (only people who can see the Projects tab get a count). */
  const usedBy = [toolWords, projectWords].filter(Boolean).join(' · ');
  const detailsCard = (
    <DetailsCard
      facts={[
        { label: 'Status', value: connection.isArchived ? 'Archived' : active ? `Active · v${active.revisionNumber}` : 'Not active yet' },
        ...(active?.activatedAt ? [{ label: 'Active since', value: formatWhen(active.activatedAt) }] : []),
        ...(usedBy ? [{ label: 'Used by', value: usedBy }] : []),
        ...(connectionType ? [{ label: 'Type', value: <ConnectionTypeLabel type={connectionType} /> }] : []),
        { label: 'Connection ID', value: connection.connectionId, mono: true, note: 'never changes' },
        { label: 'Created', value: formatWhen(connection.createdAt) },
      ]}
      footer={
        <button
          type="button"
          onClick={() => selectTab('history')}
          className="cursor-pointer rounded-sm text-sm font-semibold text-accent-text hover:underline"
        >
          {`Version history (${revisions.length})`}
        </button>
      }
    />
  );

  return (
    <DetailPageLayout
      crumbs={connectionCrumbs(params)}
      current={connection.name}
      title={connection.name}
      chip={chip}
      subtitle={subtitle || undefined}
      subtitleTitle={subtitle}
      actions={hasActions ? actions : undefined}
      actionsLabel="Connection actions"
      tabs={{ label: 'Connection sections', tabs, value: tab, onChange: selectTab }}
      notices={notices}
      infoLine={infoText}
      infoTestId="connection-info-line"
      aboveBody={
        needsItem && tab === 'settings' ? (
          <Alert tone="warning" title={CHOOSE_ITEM_MESSAGE}>
            It cannot be approved until a table or view is chosen. Testing from the Test tab submits it early as 'still setting up' so the login can be used; choose tables in Discover, then submit again.
            <span className="ml-2">
              <Button size="sm" onClick={openWizard}>
                Go to Discover
              </Button>
            </span>
          </Alert>
        ) : tab === 'settings' && !relational && !mailbox && showProblems && problems.length > 0 ? (
          <Alert tone="warning" title="Fix these first">
            <ul className="list-disc pl-5">
              {problems.map((p) => (
                <li key={p}>{p}</li>
              ))}
            </ul>
          </Alert>
        ) : null
      }
      details={detailsCard}
      overlays={dialog}
    >
          <div className="flex flex-col gap-6">
            {tab === 'items' && <ReadableItemsTab connection={connection} onDiscover={relational && canContinue ? openWizard : undefined} />}
            {tab === 'data' && relational && <DataTab connection={connection} load={dataItems} approved={active !== undefined && !connection.isArchived} onMakeTool={makeTool} onChanged={onChanged} pollMs={pollMs} />}
            {tab === 'tools' && <ConnectionToolsTab connection={connection} focusKey={toolKey} />}
            {tab === 'intake' && <EmailIntakeTab connection={connection} isActive={active !== undefined} />}
            {tab === 'projects' && (
              <ProjectLinksTab
                connection={{ id: connection.connectionId, name: connection.name, typeKey: connection.typeKey ?? '' }}
                canLink={active !== undefined && !connection.isArchived}
                links={links.state}
                reload={links.reload}
              />
            )}
            {tab === 'test' && !connection.isArchived && mailbox && (
              <section aria-label="Test connection" className="flex flex-col gap-3">
                <h3 className="section-title">Test connection</h3>
                <MailboxTestPanel connectionId={connection.connectionId} pollMs={pollMs} canRun={access.canManage} scopeName={working?.credentialScopeName} beforeRun={beforeRun} intro="The Runner signs in with the vault-held login over TLS, opens the inbox and reports in plain words what the server supports. No message is read. It tests the draft, else the active revision." />
                {earlySubmitScope !== null && <EarlySubmitNote scope={earlySubmitScope} />}
              </section>
            )}
            {tab === 'test' && !connection.isArchived && relational && (
              <section aria-label="Test connection" className="flex flex-col gap-3">
                <h3 className="section-title">Test connection</h3>
                <RelationalTestPanel connectionId={connection.connectionId} pollMs={pollMs} canRun={access.canManage} scopeName={working?.credentialScopeName} beforeRun={beforeRun} intro="The Runner connects once with the vault-held login, checks the database and reports in plain words whether the login can write. It tests the draft, else the active revision." />
                {earlySubmitScope !== null && <EarlySubmitNote scope={earlySubmitScope} />}
              </section>
            )}
            {tab === 'test' && !connection.isArchived && browser && working && (
              <section aria-label="Test connection" className="flex flex-col gap-3">
                <h3 className="section-title">Test connection</h3>
                {access.canManage ? (
                  <BrowserTestPanel connectionId={connection.connectionId} revisionId={(active ?? working).revisionId} startUrl={(active ?? working).baseUrl} pollMs={pollMs} hideSkipNote intro="The platform opens the start page once in a fresh browser, without any login, and tells you whether it loaded. It tests the active revision, else the draft." />
                ) : (
                  <p className="text-xs text-ink-muted">Testing needs permission to manage connectors.</p>
                )}
              </section>
            )}
            {tab === 'test' && !connection.isArchived && !relational && !mailbox && !browser && (
              <>
                <ConnectionTestPanel connectionId={connection.connectionId} revisions={revisions} pollMs={pollMs} beforeRun={beforeRun} />
                {earlySubmitScope !== null && <EarlySubmitNote scope={earlySubmitScope} />}
              </>
            )}
            {tab === 'test' && connection.isArchived && <ReadOnlyNote>An archived connection cannot be tested.</ReadOnlyNote>}
            {tab === 'advanced' && <ConnectionAdvancedTab connection={connection} />}
            {tab === 'approval' && owned && <ApprovalPanel connectionId={connection.connectionId} onChanged={() => onChanged('Approval updated.')} />}
            {tab === 'settings' && (
              <>
                {!readOnly && (
                  <Section title="Name and description" description="What people see in lists and when they pick this connection.">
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
                    <div className="flex flex-wrap items-center gap-2">
                      <Button disabled={busy || !renamed || name.trim() === ''} onClick={() => void run(() => connectionsClient.updateConnection(connection.connectionId, { name: name.trim(), description }), 'Name saved.', 'rename this connection')}>
                        Save name
                      </Button>
                      <span className="text-xs text-ink-soft">Renaming never changes where the connection points or which credential it uses: those change only when you save a new version.</span>
                    </div>
                  </Section>
                )}

                {loginReplacedText(working?.loginReplacedAt, working?.loginReplacedByName) && (
                  <Alert tone="warning">
                    <span data-testid="login-replaced-detail">{loginReplacedText(working?.loginReplacedAt, working?.loginReplacedByName)}</span>
                  </Alert>
                )}

                <section aria-label="Working copy" className="flex flex-col gap-4">
                  <Section title="Where it connects" description="The address, the credential it uses (by name only) and the limits. Changes become a new version.">
                    <HubLoadNotice loading={schema.state.status === 'loading'} error={schema.state.status === 'error' ? schema.state.error : null} noun="the definition's parameters" onRetry={schema.reload} />
                    {mailbox ? (
                      <MailboxDetailsSection connectionId={connection.connectionId} revision={working} canManage={access.canManage && !connection.isArchived} approved={active !== undefined && !connection.isArchived} pollMs={pollMs} />
                    ) : relational ? (
                      <RelationalDetailsSection connectionId={connection.connectionId} connectionName={connection.name} connectionDescription={connection.description} onNewDraft={onChanged} revision={working} canManage={access.canManage && !connection.isArchived} />
                    ) : (
                      <RevisionFields values={values} schemaFields={fields} onChange={setValues} disabled={readOnly} />
                    )}
                  </Section>
                </section>
              </>
            )}
            {tab === 'history' && (
              <section id="connection-version-history" aria-label="Revisions" className="flex flex-col gap-3">
                <h3 className="section-title">{`Version history (${revisions.length} ${revisions.length === 1 ? 'version' : 'versions'})`}</h3>
                  <div className="overflow-x-auto rounded-md border border-line bg-surface">
                    <table className="data-table">
                      <caption className="sr-only">Versions of this connection</caption>
                      <thead>
                        <tr>
                          <th scope="col">Version</th>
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
                            <td className="tabular-nums">{`v${r.revisionNumber}`}</td>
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
            )}
          </div>
    </DetailPageLayout>
  );
}
