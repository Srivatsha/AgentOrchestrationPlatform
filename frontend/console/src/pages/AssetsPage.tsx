/**
 * File: AssetsPage.tsx
 * The Assets module: list/create/delete typed config values, against the real
 * build-assets-service (Tier 4) endpoints. Credential-type assets render only their name and
 * scope pair -- never a value or a reveal control, by construction: `AssetSummary.valuePreview`
 * is always null for them (see `IAssetClient.ts`'s own header), so there is no code path in this
 * component capable of displaying a secret.
 *
 * Added 2026-10-30 (flat project scoping): takes an optional `projectId` prop. The standalone
 * `/assets` route renders this with no prop (unfiltered, exactly the prior behavior); a Project's
 * own Assets tab renders it with that project's id, which both narrows the list and scopes
 * newly-created assets to that project instead of the tenant-wide default.
 */
import { useState } from 'react';
import { useAssets } from '../hooks/useAssets';
import { useClients } from '../clients/ClientProvider';
import { Dialog } from '../components/Dialog';
import { IconAssets, IconLock, IconPlus, IconTrash } from '../components/icons';
import type { AssetTypeName } from '../api/IAssetClient';
import { ApiError } from '../api/errors';

const TYPE_OPTIONS: AssetTypeName[] = ['Text', 'Integer', 'Bool', 'Json', 'Credential'];

export function AssetsPage({ projectId = null }: { projectId?: string | null } = {}) {
  const { assets, isLoading, error, refresh } = useAssets(projectId);
  const { assetClient } = useClients();
  const [showCreate, setShowCreate] = useState(false);
  const [name, setName] = useState('');
  const [assetType, setAssetType] = useState<AssetTypeName>('Text');
  const [value, setValue] = useState('');
  const [credentialTargetType, setCredentialTargetType] = useState('');
  const [credentialScopeName, setCredentialScopeName] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [deletingName, setDeletingName] = useState<string | null>(null);

  async function handleCreate() {
    setFormError(null);
    setSubmitting(true);
    try {
      if (assetType === 'Credential') {
        await assetClient.upsertCredentialPointer(name.trim(), projectId, credentialTargetType.trim(), credentialScopeName.trim());
      } else {
        await assetClient.upsertValue(name.trim(), projectId, assetType, value);
      }
      setShowCreate(false);
      setName('');
      setValue('');
      setCredentialTargetType('');
      setCredentialScopeName('');
      refresh();
    } catch (e) {
      setFormError(e instanceof ApiError ? e.message : 'Failed to save asset.');
    } finally {
      setSubmitting(false);
    }
  }

  async function handleDelete(assetName: string) {
    setDeletingName(assetName);
    try {
      await assetClient.deleteAsset(assetName, projectId);
      refresh();
    } finally {
      setDeletingName(null);
    }
  }

  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center justify-between">
        <div>
          <h1 className="font-display text-xl font-semibold text-ink">Assets</h1>
          <p className="text-sm text-ink-soft">Typed config values workflows look up by name. Credentials never show a value here.</p>
        </div>
        <button type="button" onClick={() => setShowCreate(true)} className="btn-primary">
          <IconPlus size={16} />
          New asset
        </button>
      </div>

      {isLoading && <p className="text-sm text-ink-soft">Loading assets…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}

      {!isLoading && !error && assets.length === 0 && (
        <div className="card flex flex-col items-center gap-2 py-10 text-center">
          <IconAssets size={28} className="text-ink-muted" />
          <p className="text-sm text-ink-soft">No assets yet.</p>
        </div>
      )}

      {assets.length > 0 && (
        <div className="overflow-hidden rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Assets for the current tenant</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Type</th>
                <th scope="col">Value</th>
                <th scope="col">Updated</th>
                <th scope="col" aria-label="Actions" />
              </tr>
            </thead>
            <tbody>
              {assets.map((a) => (
                <tr key={a.name}>
                  <td className="font-medium text-ink">{a.name}</td>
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
                      a.valuePreview ?? '—'
                    )}
                  </td>
                  <td className="text-ink-soft">{new Date(a.updatedAt).toLocaleString()}</td>
                  <td>
                    <button
                      type="button"
                      onClick={() => handleDelete(a.name)}
                      disabled={deletingName === a.name}
                      className="btn-danger-text"
                    >
                      <IconTrash size={14} />
                      {deletingName === a.name ? 'Deleting…' : 'Delete'}
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {showCreate && (
        <Dialog title="New asset" onClose={() => setShowCreate(false)}>
          <div className="flex flex-col gap-3">
            <div>
              <label className="field-label" htmlFor="asset-name">
                Name
              </label>
              <input id="asset-name" className="field-input" value={name} onChange={(e) => setName(e.target.value)} autoFocus />
            </div>
            <div>
              <label className="field-label" htmlFor="asset-type">
                Type
              </label>
              <select id="asset-type" className="field-input" value={assetType} onChange={(e) => setAssetType(e.target.value as AssetTypeName)}>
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
                  <input id="asset-value" className="field-input" value={value} onChange={(e) => setValue(e.target.value)} />
                )}
              </div>
            )}

            {formError && (
              <p className="text-sm text-danger" role="alert">
                {formError}
              </p>
            )}
            <div className="flex justify-end gap-2 pt-1">
              <button type="button" className="btn-secondary" onClick={() => setShowCreate(false)}>
                Cancel
              </button>
              <button type="button" className="btn-primary" disabled={!name.trim() || submitting} onClick={handleCreate}>
                {submitting ? 'Saving…' : 'Save asset'}
              </button>
            </div>
          </div>
        </Dialog>
      )}
    </div>
  );
}
