/**
 * File: IAssetClient.ts
 * Added 2026-10-29 (Tier 5). Contract for the Assets module, against the real Gateway routes
 * backed by build-assets-service (Tier 4). Credential-type assets never carry a value over this
 * contract -- `AssetSummary.valuePreview` is always null for them, matching the real
 * `assets.Assets` table shape, which has no column capable of holding a secret.
 */

export type AssetTypeName = 'Text' | 'Integer' | 'Bool' | 'Json' | 'Credential';

/** One asset, matching `AssetSummary` on the Gateway. */
export interface AssetSummary {
  name: string;
  projectId: string | null;
  assetTypeName: AssetTypeName;
  valuePreview: string | null;
  credentialTargetType: string | null;
  credentialScopeName: string | null;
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

  /** Creates (`createOnly`) or updates a non-Credential asset. Rejects with a 'validation' ApiError, sending nothing, for an Integer that is not a whole number. */
  upsertValue(name: string, projectId: string | null, assetTypeName: 'Text' | 'Integer' | 'Bool' | 'Json', value: string, createOnly?: boolean): Promise<void>;

  /** Creates (`createOnly`) or updates a Credential-type asset pointer -- never a secret value itself. */
  upsertCredentialPointer(name: string, projectId: string | null, targetType: string, scopeName: string, createOnly?: boolean): Promise<void>;

  /** Deletes the row at (name, projectId) -- callers pass the ROW's own projectId, never the page's. */
  deleteAsset(name: string, projectId: string | null): Promise<void>;
}
