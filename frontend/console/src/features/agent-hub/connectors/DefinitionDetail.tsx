/**
 * File: DefinitionDetail.tsx
 * Added 2026-11-18 (build-connector-framework). One connector definition: its identity, its versions (Draft, Published,
 * Deprecated, Archived), the draft editor (a form view and a JSON view of the same manifest text), a version comparison
 * (a line diff of the two manifests), and the version actions: Publish (with the row version as `If-Match`, and a plain
 * message when the author is refused because a second person must publish), Deprecate, Archive (confirmed), Export
 * (a JSON download) and Import into this definition. Destructive actions ask for confirmation. Operations here are read
 * only: the screen has no side effect control. Names and descriptions are plain text (C16).
 * Updated 2026-11-19 (revision 1): a definition the connection wizard generated belongs to one connection and the server refuses
 * legacy saves and imports into it (409 USE_CONNECTION_WIZARD), so for such a definition this screen is read-only: no draft
 * editor, no "Import into this definition", and a note that points to the connection's wizard and Advanced tab.
 */
import { useMemo, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { DefinitionDetail as DefinitionDetailModel, DefinitionVersionSummary } from '@/shared/api/IConnectorFrameworkClient';
import { Alert, Button, JsonView, ReadOnlyNote } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { DiffText, VersionCompare } from '../VersionCompare';
import { diffLines } from '../versionDiff';
import { ConnectorIcon, FailureAlert, FrameworkStatusChip, MAKER_CHECKER_MESSAGE, USE_CONNECTION_WIZARD_MESSAGE, describeFrameworkFailure, formatWhen, type FrameworkFailure } from './connectorDisplay';
import { DefinitionDraftEditor } from './DefinitionDraftEditor';
import { ImportDialog } from './ImportDialog';
import { saveJsonText } from './saveFile';
import { useConnectorAccess } from './useConnectorAccess';

/** A confirmation waiting for the user's answer. */
type Pending = { kind: 'publish' | 'deprecate' | 'archive-version'; version: DefinitionVersionSummary } | { kind: 'archive-definition' };

/**
 * Pretty-prints manifest text for a diff (text that is not JSON is left as it is).
 * @param text The manifest text.
 * @returns Two-space indented JSON, or the text unchanged.
 */
function pretty(text: string): string {
  try {
    return JSON.stringify(JSON.parse(text), null, 2);
  } catch {
    return text;
  }
}

/**
 * The line diff of two versions' manifests.
 * @param props The two version ids.
 * @returns Loading, error or forbidden notice, or the diff (a sentence when the manifests are identical).
 * @remarks Steps: read both versions; pretty-print both manifests; diff by line; show added and removed lines with a + or - mark.
 */
export function ManifestDiff({ fromId, toId }: { fromId: string; toId: string }) {
  const { connectorDefinitionsClient } = useClients();
  const { state, reload } = useHubLoad(async () => Promise.all([connectorDefinitionsClient.getVersion(fromId), connectorDefinitionsClient.getVersion(toId)]), [connectorDefinitionsClient, fromId, toId]);
  if (state.status !== 'ready') return <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="the manifests" onRetry={reload} />;
  const [from, to] = state.data;
  const lines = diffLines(pretty(from.manifestJson), pretty(to.manifestJson));
  const changed = lines.some((l) => l.kind !== 'same');
  return (
    <div className="flex flex-col gap-2" data-testid="manifest-diff">
      {!changed && <p className="text-sm text-ink-soft">These two versions have the same manifest.</p>}
      <DiffText lines={lines} label={`Manifest changes from v${from.versionNumber} to v${to.versionNumber}`} />
    </div>
  );
}

/**
 * Shows one version's manifest read-only.
 * @param props The version id.
 * @returns The manifest as formatted JSON, or a load notice.
 */
export function ManifestViewer({ versionId }: { versionId: string }) {
  const { connectorDefinitionsClient } = useClients();
  const { state, reload } = useHubLoad(() => connectorDefinitionsClient.getVersion(versionId), [connectorDefinitionsClient, versionId]);
  if (state.status !== 'ready') return <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="this version" onRetry={reload} />;
  return <JsonView value={state.data.manifestJson} label={`Manifest of version ${state.data.versionNumber}`} testId="manifest-viewer" maxHeightClass="max-h-96" />;
}

/**
 * The definition detail page body.
 * @param props The definition to show and the back callback.
 * @returns Loading, error or forbidden notices, or the detail.
 * @remarks Steps: load the definition with its versions; hold the success notice and the last failure so they survive the reload after a change; render the body keyed by what the server holds.
 */
export function DefinitionDetail({ definitionId, onBack }: { definitionId: string; onBack(): void }) {
  const { connectorDefinitionsClient } = useClients();
  const { state, reload } = useHubLoad(() => connectorDefinitionsClient.getDefinition(definitionId), [connectorDefinitionsClient, definitionId]);
  const [notice, setNotice] = useState<string | null>(null);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);

  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={onBack}>
          Back to connectors
        </Button>
      </div>
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="this definition" onRetry={reload} />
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
        <DetailBody
          key={`${state.data.definition.isArchived}:${state.data.versions.map((v) => `${v.definitionVersionId}:${v.rowVersion}:${v.status}`).join('|')}`}
          detail={state.data}
          onChanged={(message) => {
            setFailure(null);
            setNotice(message);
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
 * The loaded definition.
 * @param props The loaded detail and the callbacks that report outcomes to the page.
 * @returns Header, draft editor, version table, comparison and the confirmation dialogs.
 * @remarks
 * Steps:
 * 1. Header: icon, name, key, engine, status and the description as plain text.
 * 2. The versions table offers View, Export, Publish (a draft, `connectors.publish`), Deprecate (a published version) and Archive (confirmed).
 * 3. Publish sends the row version of the row the page shows. The author's own publish is refused by the server (403 MAKER_CHECKER) and the page says a second person must publish.
 * 4. Every change calls `onChanged`, which reloads; a failure calls `onFailure` and changes nothing.
 */
function DetailBody({ detail, onChanged, onFailure }: { detail: DefinitionDetailModel; onChanged(message: string): void; onFailure(f: FrameworkFailure): void }) {
  const { connectorDefinitionsClient } = useClients();
  const access = useConnectorAccess();
  const { definition } = detail;
  const versions = useMemo(() => [...detail.versions].sort((a, b) => b.versionNumber - a.versionNumber), [detail.versions]);
  const [pending, setPending] = useState<Pending | null>(null);
  const [busy, setBusy] = useState(false);
  const [viewId, setViewId] = useState<string | null>(null);
  const [importing, setImporting] = useState(false);
  const imported = useRef(false);
  const draft = versions.find((v) => v.status === 'Draft');
  const working = draft ?? versions[0];
  const owned = !!definition.ownerConnectionId;
  const readOnly = !access.canManage || definition.isArchived || owned;

  /** Runs one version action, reporting the outcome to the page. */
  async function run(action: () => Promise<void>, done: string, what: string, maker?: string) {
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

  /** Confirms the waiting action. */
  function confirm() {
    if (!pending) return;
    if (pending.kind === 'archive-definition') {
      void run(() => connectorDefinitionsClient.archiveDefinition(definition.definitionId), 'Definition archived.', 'archive this definition');
      return;
    }
    const v = pending.version;
    if (pending.kind === 'publish') {
      void run(() => connectorDefinitionsClient.publishVersion(v.definitionVersionId, v.rowVersion), `Version ${v.versionNumber} is published. It can no longer be changed; edit and save to start version ${v.versionNumber + 1}.`, 'publish this version', MAKER_CHECKER_MESSAGE);
    } else if (pending.kind === 'deprecate') {
      void run(() => connectorDefinitionsClient.deprecateVersion(v.definitionVersionId), `Version ${v.versionNumber} is deprecated.`, 'deprecate this version');
    } else {
      void run(() => connectorDefinitionsClient.archiveVersion(v.definitionVersionId), `Version ${v.versionNumber} is archived.`, 'archive this version');
    }
  }

  /** Downloads one version's manifest as a JSON file named from the key and the number only. */
  async function exportVersion(v: DefinitionVersionSummary) {
    try {
      saveJsonText(`${definition.key}-v${v.versionNumber}.json`, await connectorDefinitionsClient.exportVersion(v.definitionVersionId));
    } catch (e) {
      onFailure(describeFrameworkFailure(e, 'export this version'));
    }
  }

  const dialogCopy = (() => {
    if (!pending) return null;
    if (pending.kind === 'archive-definition') {
      return { title: 'Archive definition', label: 'Archive definition', tone: 'danger' as const, body: 'Archiving the whole definition stops every tool that pins one of its versions, and new connections cannot use it. This is a kill switch and is not undone here.' };
    }
    const n = pending.version.versionNumber;
    if (pending.kind === 'publish') {
      return { title: `Publish version ${n}`, label: 'Publish', tone: 'default' as const, body: `Version ${n} becomes immutable and tools can pin it. You publish exactly what is saved. Another person with publish rights must publish; if you authored this version the server refuses.` };
    }
    if (pending.kind === 'deprecate') {
      return { title: `Deprecate version ${n}`, label: 'Deprecate', tone: 'danger' as const, body: `Tools that already pin version ${n} keep running; new tools cannot pin it.` };
    }
    return { title: `Archive version ${n}`, label: 'Archive version', tone: 'danger' as const, body: `Tools pinning version ${n} stop running and promotion of workflows that use them is refused. This is a kill switch.` };
  })();

  return (
    <div className="flex flex-col gap-6">
      <header className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h2 className="flex items-center gap-2 font-display text-xl font-semibold text-ink">
            <ConnectorIcon iconKey={definition.iconKey} size={22} />
            <span>{definition.displayName}</span>
          </h2>
          {definition.description && <p className="whitespace-pre-wrap text-sm text-ink-soft">{definition.description}</p>}
          <dl className="mt-2 flex flex-wrap gap-x-6 gap-y-1 text-sm">
            <div className="flex gap-1">
              <dt className="text-ink-soft">Key</dt>
              <dd className="font-mono">{definition.key}</dd>
            </div>
            <div className="flex gap-1">
              <dt className="text-ink-soft">Engine</dt>
              <dd>{`${definition.engine} / ${definition.provider}`}</dd>
            </div>
            <div className="flex items-center gap-1">
              <dt className="text-ink-soft">Status</dt>
              <dd>
                <FrameworkStatusChip status={definition.isArchived ? 'Archived' : definition.latestPublishedVersionId ? 'Published' : 'Draft'} />
              </dd>
            </div>
          </dl>
        </div>
        {access.canManage && !definition.isArchived && (
          <div className="flex gap-2">
            {!owned && <Button onClick={() => setImporting(true)}>Import into this definition</Button>}
            <Button variant="danger-text" onClick={() => setPending({ kind: 'archive-definition' })} disabled={busy}>
              Archive definition
            </Button>
          </div>
        )}
      </header>

      {owned && !definition.isArchived && <ReadOnlyNote>{USE_CONNECTION_WIZARD_MESSAGE}</ReadOnlyNote>}
      {definition.isArchived && <ReadOnlyNote>This definition is archived. It cannot be edited or used by new connections.</ReadOnlyNote>}
      {!definition.isArchived && !access.canManage && !owned && <ReadOnlyNote>You can view this definition, but changing it needs permission to manage connectors.</ReadOnlyNote>}

      {working && !definition.isArchived && (
        <DefinitionDraftEditor
          key={working.definitionVersionId + working.rowVersion}
          definitionId={definition.definitionId}
          version={working}
          isDraft={working.status === 'Draft'}
          readOnly={readOnly}
          onSaved={() => onChanged('Draft saved.')}
          onFailure={onFailure}
        />
      )}

      <section aria-label="Versions" className="flex flex-col gap-3">
        <h3 className="font-display text-lg font-semibold text-ink">Versions</h3>
        {versions.length === 0 ? (
          <p className="text-sm text-ink-soft">No versions yet.</p>
        ) : (
          <div className="overflow-x-auto rounded-md border border-line bg-surface">
            <table className="data-table">
              <caption className="sr-only">Versions of this definition</caption>
              <thead>
                <tr>
                  <th scope="col">Version</th>
                  <th scope="col">Status</th>
                  <th scope="col">Saved</th>
                  <th scope="col">Published</th>
                  <th scope="col">Actions</th>
                </tr>
              </thead>
              <tbody>
                {versions.map((v) => (
                  <tr key={v.definitionVersionId} data-testid={`version-${v.versionNumber}`}>
                    <td className="tabular-nums">{`v${v.versionNumber}`}</td>
                    <td>
                      <FrameworkStatusChip status={v.status} />
                    </td>
                    <td>{formatWhen(v.authoredAt)}</td>
                    <td>{formatWhen(v.publishedAt)}</td>
                    <td>
                      <span className="flex flex-wrap gap-1">
                        <Button size="sm" variant="ghost" onClick={() => setViewId(viewId === v.definitionVersionId ? null : v.definitionVersionId)} aria-label={`View manifest of version ${v.versionNumber}`}>
                          {viewId === v.definitionVersionId ? 'Hide' : 'View'}
                        </Button>
                        <Button size="sm" variant="ghost" onClick={() => void exportVersion(v)} aria-label={`Export version ${v.versionNumber}`}>
                          Export
                        </Button>
                        {v.status === 'Draft' && access.canPublish && !definition.isArchived && (
                          <Button size="sm" variant="primary" disabled={busy} onClick={() => setPending({ kind: 'publish', version: v })} aria-label={`Publish version ${v.versionNumber}`}>
                            Publish
                          </Button>
                        )}
                        {v.status === 'Published' && access.canManage && (
                          <Button size="sm" variant="ghost" disabled={busy} onClick={() => setPending({ kind: 'deprecate', version: v })} aria-label={`Deprecate version ${v.versionNumber}`}>
                            Deprecate
                          </Button>
                        )}
                        {v.status !== 'Archived' && access.canManage && (
                          <Button size="sm" variant="danger-text" disabled={busy} onClick={() => setPending({ kind: 'archive-version', version: v })} aria-label={`Archive version ${v.versionNumber}`}>
                            Archive
                          </Button>
                        )}
                      </span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {draft && !access.canPublish && !definition.isArchived && <p className="text-xs text-ink-muted">Publishing needs permission to publish connectors, and the person who saved a version cannot publish it.</p>}
        {viewId && <ManifestViewer versionId={viewId} />}
      </section>

      <section aria-label="Compare versions" className="flex flex-col gap-3">
        <h3 className="font-display text-lg font-semibold text-ink">Compare versions</h3>
        <VersionCompare versions={versions.map((v) => ({ id: v.definitionVersionId, versionNumber: v.versionNumber, status: v.status }))}>
          {(fromId, toId) => <ManifestDiff fromId={fromId} toId={toId} />}
        </VersionCompare>
      </section>

      {pending && dialogCopy && (
        <ConfirmDialog title={dialogCopy.title} confirmLabel={dialogCopy.label} tone={dialogCopy.tone} busy={busy} onConfirm={confirm} onCancel={() => setPending(null)}>
          {dialogCopy.body}
        </ConfirmDialog>
      )}
      {importing && (
        <ImportDialog
          existingDefinitionId={definition.definitionId}
          onImported={() => {
            imported.current = true;
          }}
          onClose={() => {
            setImporting(false);
            if (imported.current) onChanged('Imported as a new draft. Review it below.');
          }}
          onOpenDraft={() => {
            setImporting(false);
            onChanged('Imported as a new draft. Review it below.');
          }}
        />
      )}
    </div>
  );
}
