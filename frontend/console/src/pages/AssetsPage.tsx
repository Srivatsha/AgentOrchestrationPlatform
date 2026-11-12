/**
 * File: AssetsPage.tsx
 * The Assets module: list/create/edit/delete typed config values, against the real
 * build-assets-service (Tier 4) endpoints. Credential-type assets render only their name and
 * scope pair -- never a value or a reveal control, by construction: `AssetSummary.valuePreview`
 * is always null for them (see `IAssetClient.ts`'s own header), so there is no code path in this
 * component capable of displaying a secret.
 *
 * Updated 2026-11-11 (build-project-scoping): the standalone route has a project selector backed by the URL (`?projectId=`), with an explicit "All projects".
 * Added 2026-10-30 (flat project scoping): takes an optional `projectId` prop. The standalone
 * `/assets` route renders this with no prop (unfiltered, exactly the prior behavior); a Project's
 * own Assets tab renders it with that project's id, which both narrows the list and scopes
 * newly-created assets to that project instead of the tenant-wide default.
 *
 * 2026-11-07 (build-console-module-fixes, G11-G14):
 * - G11: each row has Edit (name, type and scope are fixed; only the value or credential pointer
 *   changes) and "New asset" is create-only, so an existing name is refused (409) instead of silently
 *   overwritten.
 * - G12: Delete sends the ROW's own projectId, and row keys include the scope, so a project override
 *   and the tenant default of the same name are distinct rows.
 * - G13: Delete asks for confirmation first, and a failed delete shows an alert instead of vanishing.
 * - G14: a Bool form sends the value it shows; Integer, Json and credential fields are validated at
 *   the form before anything is sent, and the server's 400 message is shown if it still refuses.
 *
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader, Toolbar, EmptyState and the shared Button; the delete confirm uses the danger tone.
 *
 * Updated 2026-11-08 (build-console-permission-gating): New asset, Edit and Delete each show only when the permission matrix allows `asset.create` / `asset.edit` / `asset.delete`; the row Actions column disappears when neither row action is allowed, and with none allowed a read-only note shows.
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/assets`).
 */
import { useState } from 'react';
import { useProjectScope } from '../projects/useProjectScope';
import { ProjectDropdown } from '../components/ProjectDropdown';
import { useAssets } from '../hooks/useAssets';
import { useClients } from '../clients/ClientProvider';
import { Button, EmptyState, JsonInline, PageHeader, ReadOnlyNote, Toolbar } from '../components/ui';
import { Dialog } from '../components/Dialog';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { IconAssets, IconEdit, IconLock, IconPlus, IconTrash } from '../components/icons';
import type { AssetSummary, AssetTypeName } from '../api/IAssetClient';
import { ApiError } from '../api/errors';
import { useCanDo, useIsReadOnly } from '../auth/permissionMatrix';
import { assetRowKey, defaultValueFor, validateAssetForm } from './assetValidation';

const TYPE_OPTIONS: AssetTypeName[] = ['Text', 'Integer', 'Bool', 'Json', 'Credential'];

/**
 * The Assets page: list, create, edit and delete typed config values.
 * @param projectId Optional fixed project scope (a Project's Assets tab); null on the standalone /assets route, where the URL's `projectId` applies.
 * @remarks
 * Steps:
 * 1. Resolve the scope: the fixed prop, else the URL's `projectId`, else All projects (null). Standalone shows a project selector. Load the assets for that scope from the server (All projects is sent as an unscoped query, never merged here).
 * 2. "New asset" opens the form in create mode; a row's Edit opens it pre-filled with name and type fixed.
 * 3. Save validates on the client, then sends create-only (create) or upsert (edit); errors show in the form.
 * 4. Delete opens a confirmation naming the row's scope; confirming deletes with the row's own projectId,
 *    and a failure shows an alert on the page.
 */
export function AssetsPage({ projectId: fixedProjectId = null }: { projectId?: string | null } = {}) {
  const urlScope = useProjectScope();
  const projectId = fixedProjectId ?? urlScope.projectId;
  const { assets, isLoading, error, refresh } = useAssets(projectId);
  const { assetClient } = useClients();
  const canCreate = useCanDo('asset.create');
  const canEdit = useCanDo('asset.edit');
  const canDelete = useCanDo('asset.delete');
  const readOnly = useIsReadOnly(['asset.create', 'asset.edit', 'asset.delete']);
  const [showForm, setShowForm] = useState(false);
  const [editing, setEditing] = useState<AssetSummary | null>(null);
  const [name, setName] = useState('');
  const [assetType, setAssetType] = useState<AssetTypeName>('Text');
  const [value, setValue] = useState('');
  const [credentialTargetType, setCredentialTargetType] = useState('');
  const [credentialScopeName, setCredentialScopeName] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [deleteTarget, setDeleteTarget] = useState<AssetSummary | null>(null);
  const [deleting, setDeleting] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);

  /** Opens the form in create mode with empty fields and the Text default. */
  function openCreate() {
    setEditing(null);
    setName('');
    setAssetType('Text');
    setValue(defaultValueFor('Text'));
    setCredentialTargetType('');
    setCredentialScopeName('');
    setFormError(null);
    setShowForm(true);
  }

  /**
   * Opens the form in edit mode for one row.
   * @param a The row. Name, type and scope stay fixed; a Credential row prefills only its pointer, never a value.
   */
  function openEdit(a: AssetSummary) {
    setEditing(a);
    setName(a.name);
    setAssetType(a.assetTypeName);
    setValue(a.assetTypeName === 'Bool' ? (a.valuePreview ?? 'true').toLowerCase() : (a.valuePreview ?? ''));
    setCredentialTargetType(a.credentialTargetType ?? '');
    setCredentialScopeName(a.credentialScopeName ?? '');
    setFormError(null);
    setShowForm(true);
  }

  /** Closes the form without saving. */
  function closeForm() {
    setShowForm(false);
    setEditing(null);
  }

  /**
   * Saves the form.
   * @remarks
   * Steps:
   * 1. Validate on the client; a problem is shown in the form and nothing is sent.
   * 2. Create sends create-only against the page's scope; edit sends an upsert against the row's own scope.
   * 3. On success close and refresh; on 409 say the name is taken, otherwise show the server message.
   */
  async function handleSave() {
    setFormError(null);
    const problem = validateAssetForm({ name, type: assetType, value, credentialTargetType, credentialScopeName });
    if (problem) {
      setFormError(problem);
      return;
    }
    const scope = editing ? editing.projectId : projectId;
    const createOnly = editing === null;
    setSubmitting(true);
    try {
      if (assetType === 'Credential') {
        await assetClient.upsertCredentialPointer(name.trim(), scope, credentialTargetType.trim(), credentialScopeName.trim(), createOnly);
      } else {
        await assetClient.upsertValue(name.trim(), scope, assetType, value, createOnly);
      }
      closeForm();
      refresh();
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        setFormError(`An asset named "${name.trim()}" already exists here. Use Edit on that row to change it.`);
      } else {
        setFormError(e instanceof ApiError ? e.message : 'Failed to save asset.');
      }
    } finally {
      setSubmitting(false);
    }
  }

  /**
   * Deletes the confirmed row.
   * @remarks
   * Steps:
   * 1. Delete with the row's own name and projectId (never the page's).
   * 2. On success refresh.
   * 3. On failure show an alert with the reason.
   * 4. Always close the confirmation.
   */
  async function handleDeleteConfirmed() {
    if (!deleteTarget) return;
    const target = deleteTarget;
    setDeleting(true);
    setActionError(null);
    try {
      await assetClient.deleteAsset(target.name, target.projectId);
      refresh();
    } catch (e) {
      setActionError(`Could not delete "${target.name}": ${e instanceof ApiError ? e.message : 'the request failed.'}`);
    } finally {
      setDeleting(false);
      setDeleteTarget(null);
    }
  }

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        help="assets"
        title="Assets"
        subtitle="Typed config values workflows look up by name. Credentials never show a value here."
        className="mb-0"
        actions={
          <>
            {!fixedProjectId && <ProjectDropdown />}
            {canCreate && (
              <Toolbar label="Asset actions">
                <Button variant="primary" onClick={openCreate}>
                  <IconPlus size={16} />
                  New asset
                </Button>
              </Toolbar>
            )}
          </>
        }
      />

      {readOnly && <ReadOnlyNote>You can view assets, but your personas do not allow creating, editing or deleting them.</ReadOnlyNote>}

      {actionError && (
        <p className="text-sm text-danger" role="alert">
          {actionError}
        </p>
      )}
      {isLoading && <p className="text-sm text-ink-soft">Loading assets…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}

      {!isLoading && !error && assets.length === 0 && (
        <EmptyState icon={<IconAssets size={28} />} title="No assets yet." />
      )}

      {assets.length > 0 && (
        <div className="overflow-hidden rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Assets for the current tenant</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Scope</th>
                <th scope="col">Type</th>
                <th scope="col">Value</th>
                <th scope="col">Updated</th>
                {(canEdit || canDelete) && <th scope="col" aria-label="Actions" />}
              </tr>
            </thead>
            <tbody>
              {assets.map((a) => (
                <tr key={assetRowKey(a)}>
                  <td className="font-medium text-ink">{a.name}</td>
                  <td className="text-ink-soft">{a.projectId ? 'Project' : 'Tenant default'}</td>
                  <td>
                    <span className="inline-flex items-center gap-1 rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs font-medium text-ink-soft">
                      {a.assetTypeName === 'Credential' && <IconLock size={11} />}
                      {a.assetTypeName}
                    </span>
                  </td>
                  <td className="font-mono text-xs text-ink-soft">
                    {a.assetTypeName === 'Credential' ? (
                      <span className="italic text-ink-muted">{a.credentialTargetType}/{a.credentialScopeName} (never shown)</span>
                    ) : (
                      a.valuePreview === null || a.valuePreview === undefined ? '—' : a.assetTypeName === 'Json' ? <JsonInline text={a.valuePreview} /> : a.valuePreview
                    )}
                  </td>
                  <td className="text-ink-soft">{new Date(a.updatedAt).toLocaleString()}</td>
                  {(canEdit || canDelete) && (
                    <td>
                      <div className="flex items-center justify-end gap-1">
                        {canEdit && (
                          <Button size="sm" onClick={() => openEdit(a)} aria-label={`Edit ${a.name}`}>
                            <IconEdit size={14} />
                            Edit
                          </Button>
                        )}
                        {canDelete && (
                          <Button variant="danger-text" onClick={() => setDeleteTarget(a)} aria-label={`Delete ${a.name}`}>
                            <IconTrash size={14} />
                            Delete
                          </Button>
                        )}
                      </div>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {deleteTarget && (
        <ConfirmDialog
          title="Delete asset"
          confirmLabel="Delete"
          tone="danger"
          busy={deleting}
          onConfirm={handleDeleteConfirmed}
          onCancel={() => setDeleteTarget(null)}
        >
          Delete <strong className="text-ink">{deleteTarget.name}</strong> ({deleteTarget.projectId ? 'project asset' : 'tenant default'})? Workflows that look
          it up by name will stop finding this value.
        </ConfirmDialog>
      )}

      {showForm && (
        <Dialog title={editing ? 'Edit asset' : 'New asset'} onClose={closeForm}>
          <div className="flex flex-col gap-3">
            <div>
              <label className="field-label" htmlFor="asset-name">
                Name
              </label>
              <input
                id="asset-name"
                className="field-input"
                value={name}
                onChange={(e) => setName(e.target.value)}
                disabled={editing !== null}
                autoFocus={editing === null}
              />
            </div>
            <div>
              <label className="field-label" htmlFor="asset-type">
                Type
              </label>
              <select
                id="asset-type"
                className="field-input"
                value={assetType}
                disabled={editing !== null}
                onChange={(e) => {
                  const t = e.target.value as AssetTypeName;
                  setAssetType(t);
                  setValue(defaultValueFor(t));
                }}
              >
                {TYPE_OPTIONS.map((t) => (
                  <option key={t} value={t}>
                    {t}
                  </option>
                ))}
              </select>
            </div>

            {assetType === 'Credential' ? (
              <>
                <div>
                  <label className="field-label" htmlFor="asset-cred-target">
                    Credential target type
                  </label>
                  <input
                    id="asset-cred-target"
                    className="field-input"
                    placeholder="e.g. Salesforce"
                    value={credentialTargetType}
                    onChange={(e) => setCredentialTargetType(e.target.value)}
                    autoFocus={editing !== null}
                  />
                </div>
                <div>
                  <label className="field-label" htmlFor="asset-cred-scope">
                    Credential scope name
                  </label>
                  <input
                    id="asset-cred-scope"
                    className="field-input"
                    placeholder="e.g. read-only"
                    value={credentialScopeName}
                    onChange={(e) => setCredentialScopeName(e.target.value)}
                  />
                </div>
                <p className="text-xs text-ink-muted">
                  This is a pointer only -- the secret itself lives in the Credential Broker and is never entered or shown here.
                </p>
              </>
            ) : (
              <div>
                <label className="field-label" htmlFor="asset-value">
                  Value
                </label>
                {assetType === 'Bool' ? (
                  <select id="asset-value" className="field-input" value={value} onChange={(e) => setValue(e.target.value)}>
                    <option value="true">true</option>
                    <option value="false">false</option>
                  </select>
                ) : (
                  <input id="asset-value" className="field-input" value={value} onChange={(e) => setValue(e.target.value)} autoFocus={editing !== null} />
                )}
              </div>
            )}

            {formError && (
              <p className="text-sm text-danger" role="alert">
                {formError}
              </p>
            )}
            <div className="flex justify-end gap-2 pt-1">
              <Button onClick={closeForm}>Cancel</Button>
              <Button variant="primary" disabled={!name.trim() || submitting} onClick={handleSave}>
                {submitting ? 'Saving…' : editing ? 'Save changes' : 'Create asset'}
              </Button>
            </div>
          </div>
        </Dialog>
      )}
    </div>
  );
}
