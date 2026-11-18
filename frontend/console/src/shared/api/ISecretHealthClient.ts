/**
 * File: ISecretHealthClient.ts
 * The Admin-only secret-health read (`GET /api/v1/admin/secret-health`, build-vault-secrets). Names only, never
 * values. The Console shows a "Rotation needed" badge from it; the rotation procedure is in docs/secrets.md.
 */

/** Health of one secret. */
export type SecretHealthState = 'Ok' | 'RotationNeeded' | 'RefusedRefresh';

/** Why a secret is not Ok. */
export type SecretHealthReason =
  | 'None'
  | 'KeyTooOld'
  | 'SingleKeyOnly'
  | 'InvalidRing'
  | 'GenerationRegressed'
  | 'UnannouncedActivation'
  | 'DroppedKeyInUse'
  | 'KeyMaterialChanged'
  | 'UnlistedActivation'
  | 'ActiveKeyRetired'
  | 'RetiredKeyReturned'
  | 'GenerationOutOfRange';

/** One secret's health row. */
export interface SecretHealthItem {
  readonly name: string;
  readonly state: SecretHealthState;
  readonly reason: SecretHealthReason;
}

/** Reads secret health. */
export interface ISecretHealthClient {
  /** Lists the health of every watched secret (Admin only; rejects with an ApiError otherwise). */
  getSecretHealth(): Promise<SecretHealthItem[]>;
}
