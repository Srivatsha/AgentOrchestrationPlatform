/**
 * File: SecureTextPicker.tsx
 * Added 2026-11-25 (build-destination-simplification). The browser tool editor's secure text control for `type_into`: the author
 * picks a CREDENTIAL ASSET (an asset of type Credential in the tool's project or shared: a pointer to a vault scope, never a stored
 * secret) and a field (username or password). The editor saves them as the fixed `secureTextRef = { credentialAsset, field }`. The model
 * never chooses or sees the reference, and there is no text box for a secret. At the moment of typing the Runner resolves the asset,
 * leases the secret from the Broker and types it only on the browser connection's start-URL origin.
 */
import { useClients } from '@/shared/api/ClientProvider';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import { Alert } from '@/shared/ui';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import type { SecureField } from './browserTool';

/**
 * Keeps the Credential assets a tool in `projectId` may name.
 * @param assets Every asset the caller can see.
 * @param projectId The tool's project, or null for a tenant-wide tool.
 * @returns Credential-type assets that are shared (no project) or belong to the tool's project, sorted by name.
 */
export function credentialAssetsFor(assets: readonly AssetSummary[], projectId: string | null): AssetSummary[] {
  return assets
    .filter((a) => a.assetTypeName === 'Credential' && (a.projectId === null || a.projectId === projectId))
    .sort((a, b) => a.name.localeCompare(b.name));
}

/**
 * The secure text fieldset.
 * @param props The chosen asset name and field, the change callbacks, the tool's project, the connection's start host (for the note), whether the form is read-only and whether secure text is on.
 * @returns The checkbox, and when on: the Credential asset picker, the field picker, the typing-origin note and the no-assets hint.
 * @remarks Steps: load the assets once; offer the shared and same-project Credential assets; an asset saved earlier that is no longer listed stays selectable so a save does not silently drop it; say where the value may be typed.
 */
export function SecureTextPicker({
  secure,
  asset,
  field,
  projectId,
  startHost,
  readOnly,
  onToggle,
  onAsset,
  onField,
}: {
  secure: boolean;
  asset: string;
  field: SecureField | '';
  projectId: string | null;
  startHost: string;
  readOnly: boolean;
  onToggle(on: boolean): void;
  onAsset(name: string): void;
  onField(field: SecureField): void;
}) {
  const { assetClient } = useClients();
  const assets = useHubLoad(() => assetClient.listAssets(null), [assetClient]);
  const list = assets.state.status === 'ready' ? credentialAssetsFor(assets.state.data, projectId) : [];
  const missing = asset !== '' && !list.some((a) => a.name === asset);
  return (
    <fieldset className="flex flex-col gap-2 rounded-md border border-line bg-surface-2 p-3" disabled={readOnly} data-testid="secure-text">
      <legend className="field-label">Secure text (from a Credential asset)</legend>
      <label className="flex items-center gap-2 text-sm">
        <input type="checkbox" checked={secure} onChange={(e) => onToggle(e.target.checked)} />
        Type a secure value from a Credential asset instead of text from the model
      </label>
      {secure && (
        <>
          <HubLoadNotice loading={assets.state.status === 'loading'} error={assets.state.status === 'error' ? assets.state.error : null} noun="the Credential assets" onRetry={assets.reload} />
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <div>
              <label className="field-label" htmlFor="secure-asset">
                Credential asset
              </label>
              <select id="secure-asset" className="field-input" value={asset} onChange={(e) => onAsset(e.target.value)}>
                <option value="">Choose a Credential asset</option>
                {missing && <option value={asset}>{`${asset} (not found)`}</option>}
                {list.map((a) => (
                  <option key={`${a.projectId ?? 'shared'}/${a.name}`} value={a.name}>
                    {a.projectId === null ? `${a.name} (shared)` : a.name}
                  </option>
                ))}
              </select>
            </div>
            <div>
              <label className="field-label" htmlFor="secure-field">
                Credential field
              </label>
              <select id="secure-field" className="field-input" value={field === '' ? 'password' : field} onChange={(e) => onField(e.target.value === 'username' ? 'username' : 'password')}>
                <option value="username">Username</option>
                <option value="password">Password</option>
              </select>
            </div>
          </div>
          {assets.state.status === 'ready' && list.length === 0 && <Alert tone="warning">There is no Credential asset in this tool's project or shared. Create one on the Assets page (type Credential, pointing at a vault login), then come back.</Alert>}
          <p className="text-xs text-ink-soft" data-testid="secure-host-note">
            {startHost !== ''
              ? `The value is typed only on this browser connection's own site, ${startHost} (its start URL), checked at the moment of typing in every frame. On any other site the step is refused.`
              : "The value is typed only on this browser connection's own site (its start URL), checked at the moment of typing in every frame. On any other site the step is refused."}
          </p>
        </>
      )}
      <p className="text-xs text-ink-muted">The model never chooses the asset and never sees the value. The secret itself is never shown or entered on this screen, and it is masked in screenshots and left out of traces.</p>
    </fieldset>
  );
}
