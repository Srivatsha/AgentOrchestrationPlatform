/**
 * File: IAssetClient.ts
 * Added 2026-10-29 (Tier 5). Contract for the Assets module, against the real Gateway routes
 * backed by build-assets-service (Tier 4). Credential-type assets never carry a value over this
 * contract -- `AssetSummary.valuePreview` is always null for them, matching the real
 * `assets.Assets` table shape, which has no column capable of holding a secret.
 * Updated 2026-11-11 (build-asset-secrets): isSecret, valueWithheld and the null-value Text upsert.
 */

import type { Paged } from './types';

export type AssetTypeName = 'Text' | 'Integer' | 'Bool' | 'Json' | 'Credential';

/** One asset, matching `AssetSummary` on the Gateway. */
export interface AssetSummary {
  name: string;
  projectId: string | null;
  assetTypeName: AssetTypeName;
  valuePreview: string | null;
  /** True for a write-only secret Text asset (build-asset-secrets). Absent on older servers: treat as false. */
  isSecret?: boolean;
  /** True when the server withheld the value; the Console shows "Secret value hidden". Absent: false. */
  valueWithheld?: boolean;
  credentialTargetType: string | null;
  credentialScopeName: string | null;
  /** Credential only (build-project-connections): UsernamePassword, Microsoft365App, ApiCredential, or null/absent when not stated. */
  credentialKind?: string | null;
  /** The asset id (the server sends it on every row; opens a Credential asset's usage view). */
  assetId?: string;
  updatedAt: string;
}

/*
 * 2026-11-07 (build-console-module-fixes, G11): both write methods take a trailing `createOnly`.
 * True means "create, and fail with a 409 ApiError if the name is already taken at that scope";
 * false/omitted is an edit (replace the existing row's value). Row identity is (name, projectId).
 */

/** Contract for the Assets module. */
export interface IAssetClient {
  /** Lists assets visible to the ambient tenant. Added 2026-10-30 (flat project scoping): with
   * `projectId` given, narrowed to that project's own assets; with it omitted/null, unfiltered. */
  listAssets(projectId?: string | null): Promise<AssetSummary[]>;

  /**
   * Lists ONE page of assets (the server pages and counts after its project-access filter); `projectId` narrows as in `listAssets`.
   * `sharedOnly` asks for tenant-wide assets only (no project), the Shared view, so the total and pages stay correct.
   */
  listAssetsPage(projectId: string | null | undefined, sharedOnly: boolean, page: number, pageSize: number): Promise<Paged<AssetSummary>>;

  /**
   * Creates (`createOnly`) or updates a non-Credential asset. Rejects with a 'validation' ApiError, sending nothing, for an Integer that is not a whole number.
   * `value` may be null only for a Text edit that keeps a stored secret (no textValue is sent). `isSecret` (Text only) is sent as given when defined.
   */
  upsertValue(name: string, projectId: string | null, assetTypeName: 'Text' | 'Integer' | 'Bool' | 'Json', value: string | null, createOnly?: boolean, isSecret?: boolean): Promise<void>;

  /** Creates (`createOnly`) or updates a Credential-type asset pointer -- never a secret value itself. `kind` is sent only when given ('' clears it to not stated; omitted keeps the stored kind). A 409 CREDENTIAL_ASSET_LINKED means a project link uses the asset (its `detail` names the connections). */
  upsertCredentialPointer(name: string, projectId: string | null, targetType: string, scopeName: string, createOnly?: boolean, kind?: string): Promise<void>;

  /** Deletes the row at (name, projectId) -- callers pass the ROW's own projectId, never the page's. */
  deleteAsset(name: string, projectId: string | null): Promise<void>;
}
