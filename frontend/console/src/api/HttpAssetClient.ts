/**
 * File: HttpAssetClient.ts
 * The real `IAssetClient` implementation, against the real Gateway routes in `AssetsController.cs`.
 * `upsertValue`'s single string `value` is mapped to whichever typed field the Gateway's
 * `UpsertAssetRequest` actually expects for the given type -- the UI always collects a plain
 * string from its form fields; this is the one place that gets parsed into the right wire shape.
 */
import { apiFetch } from './httpClient';
import type { AssetSummary, IAssetClient } from './IAssetClient';

/** HTTP-backed `IAssetClient`. */
export class HttpAssetClient implements IAssetClient {
  /** @inheritdoc */
  listAssets(projectId?: string | null): Promise<AssetSummary[]> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return apiFetch<AssetSummary[]>(`/api/v1/assets${qs}`);
  }

  /** @inheritdoc */
  upsertValue(name: string, projectId: string | null, assetTypeName: 'Text' | 'Integer' | 'Bool' | 'Json', value: string): Promise<void> {
    const body: Record<string, unknown> = { name, projectId, assetTypeName };
    if (assetTypeName === 'Text') body.textValue = value;
    else if (assetTypeName === 'Integer') body.integerValue = Number(value);
    else if (assetTypeName === 'Bool') body.boolValue = value === 'true';
    else if (assetTypeName === 'Json') body.jsonValue = value;
    return apiFetch('/api/v1/assets', { method: 'PUT', body });
  }

  /** @inheritdoc */
  upsertCredentialPointer(name: string, projectId: string | null, targetType: string, scopeName: string): Promise<void> {
    return apiFetch('/api/v1/assets', {
      method: 'PUT',
      body: { name, projectId, assetTypeName: 'Credential', credentialTargetType: targetType, credentialScopeName: scopeName },
    });
  }

  /** @inheritdoc */
  deleteAsset(name: string, projectId: string | null): Promise<void> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return apiFetch(`/api/v1/assets/${encodeURIComponent(name)}${qs}`, { method: 'DELETE' });
  }
}
