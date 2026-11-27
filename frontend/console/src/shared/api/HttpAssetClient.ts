/**
 * File: HttpAssetClient.ts
 * The real `IAssetClient` implementation, against the real Gateway routes in `AssetsController.cs`.
 * `upsertValue`'s single string `value` is mapped to whichever typed field the Gateway's
 * `UpsertAssetRequest` actually expects for the given type -- the UI always collects a plain
 * string from its form fields; this is the one place that gets parsed into the right wire shape.
 * Updated 2026-11-11 (build-asset-secrets): a Text upsert may carry isSecret and may omit textValue (null) to keep a stored secret.
 */
import { apiFetch, fetchAllPages, fetchPage } from './httpClient';
import type { Paged } from './types';
import type { AssetSummary, IAssetClient } from './IAssetClient';
import { ApiError } from './errors';

/**
 * Parses an Integer asset's text into the wire number.
 * @param value The text the user typed.
 * @returns The whole number.
 * @throws ApiError ('validation', nothing sent) when the text is not a whole number -- never a silent null/0 (G14).
 */
export function parseIntegerValue(value: string): number {
  const trimmed = value.trim();
  const n = Number(trimmed);
  if (!/^-?\d+$/.test(trimmed) || !Number.isSafeInteger(n)) {
    throw new ApiError('An Integer asset needs a whole-number value.', null, 'validation');
  }
  return n;
}

/** HTTP-backed `IAssetClient`. */
export class HttpAssetClient implements IAssetClient {
  /** @inheritdoc */
  listAssets(projectId?: string | null): Promise<AssetSummary[]> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return fetchAllPages<AssetSummary>(`/api/v1/assets${qs}`);
  }

  /** @inheritdoc */
  listAssetsPage(projectId: string | null | undefined, sharedOnly: boolean, page: number, pageSize: number): Promise<Paged<AssetSummary>> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : sharedOnly ? '?sharedOnly=true' : '';
    return fetchPage<AssetSummary>(`/api/v1/assets${qs}`, page, pageSize);
  }

  /** @inheritdoc */
  async upsertValue(name: string, projectId: string | null, assetTypeName: 'Text' | 'Integer' | 'Bool' | 'Json', value: string | null, createOnly = false, isSecret?: boolean): Promise<void> {
    // Steps: parse the typed value first (an invalid Integer throws before any request), then send.
    // A null Text value omits textValue (keeps a stored secret); isSecret is sent only for Text, when given.
    const body: Record<string, unknown> = { name, projectId, assetTypeName, createOnly };
    if (assetTypeName === 'Text') {
      if (value !== null) body.textValue = value;
      if (isSecret !== undefined) body.isSecret = isSecret;
    }
    else if (assetTypeName === 'Integer') body.integerValue = parseIntegerValue(value ?? '');
    else if (assetTypeName === 'Bool') body.boolValue = (value ?? '').toLowerCase() === 'true';
    else if (assetTypeName === 'Json') body.jsonValue = value ?? '';
    return apiFetch('/api/v1/assets', { method: 'PUT', body });
  }

  /** @inheritdoc */
  upsertCredentialPointer(name: string, projectId: string | null, targetType: string, scopeName: string, createOnly = false, kind?: string): Promise<void> {
    const body: Record<string, unknown> = { name, projectId, assetTypeName: 'Credential', credentialTargetType: targetType, credentialScopeName: scopeName, createOnly };
    if (kind !== undefined) body.credentialKind = kind;
    return apiFetch('/api/v1/assets', { method: 'PUT', body });
  }

  /** @inheritdoc */
  deleteAsset(name: string, projectId: string | null): Promise<void> {
    const qs = projectId ? `?projectId=${encodeURIComponent(projectId)}` : '';
    return apiFetch(`/api/v1/assets/${encodeURIComponent(name)}${qs}`, { method: 'DELETE' });
  }
}
