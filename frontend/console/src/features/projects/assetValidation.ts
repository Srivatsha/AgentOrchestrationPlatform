/**
 * File: assetValidation.ts
 * Added 2026-11-07 (build-console-module-fixes, G14). Client-side checks for the asset form, run
 * before anything is sent, so a bad value is stopped at the form with a message instead of being turned
 * into a silent default. The server still validates (400); this is the friendly first line.
 * Updated 2026-11-11 (build-asset-secrets): secret rules (a secret needs a value on create; un-secreting needs a new value).
 * Updated 2026-11-12 (build-asset-secrets): a typed secret value must be at least 8 characters.
 */
import type { AssetTypeName } from '@/shared/api/IAssetClient';

/** The server's minimum length for a secret Text value. */
export const SECRET_MIN_LENGTH = 8;

/** The exact message the server returns for a too-short secret; mirrored client-side. */
export const SECRET_TOO_SHORT_MESSAGE = 'A secret value must be at least 8 characters.';

/** What the asset form holds, as the user typed it. */
export interface AssetFormValues {
  name: string;
  type: AssetTypeName;
  value: string;
  credentialTargetType: string;
  credentialScopeName: string;
  /** Text only: the Secret checkbox. */
  isSecret?: boolean;
  /** Edit only: whether the stored asset is currently secret. */
  wasSecret?: boolean;
  /** True when editing an existing asset. */
  isEdit?: boolean;
}

/**
 * Validates the asset form.
 * @param v The form values.
 * @returns A message describing the first problem, or null when the form is valid.
 * @remarks
 * Steps:
 * 1. A blank name is invalid.
 * 2. Integer must be a whole number (digits with an optional leading minus, within the safe range).
 * 3. Json must parse.
 * 4. Credential needs both a target type and a scope name.
 * 5. Secret Text: creating needs a value; un-secreting an existing secret needs a new value (the old one is never readable).
 * 6. A typed secret value must be at least 8 characters (the server's rule, same message).
 * 7. Other Text and Bool have no further rule.
 */
export function validateAssetForm(v: AssetFormValues): string | null {
  if (!v.name.trim()) return 'A name is required.';
  if (v.type === 'Integer') {
    const t = v.value.trim();
    if (!/^-?\d+$/.test(t) || !Number.isSafeInteger(Number(t))) return 'An Integer asset needs a whole-number value, for example 42.';
  }
  if (v.type === 'Json') {
    try {
      JSON.parse(v.value);
    } catch {
      return 'A Json asset needs a valid JSON value, for example {"a": 1}.';
    }
  }
  if (v.type === 'Text' && v.isSecret && !v.isEdit && !v.value) return 'A secret asset needs a value.';
  if (v.type === 'Text' && v.isSecret && v.value && v.value.length < SECRET_MIN_LENGTH) return SECRET_TOO_SHORT_MESSAGE;
  if (v.type === 'Text' && v.isEdit && v.wasSecret && !v.isSecret && !v.value) {
    return 'Enter a new value to make this asset not secret. The old secret value cannot be shown or kept.';
  }
  if (v.type === 'Credential') {
    if (!v.credentialTargetType.trim()) return 'A credential asset needs a target type.';
    if (!v.credentialScopeName.trim()) return 'A credential asset needs a scope name.';
  }
  return null;
}

/**
 * The value a fresh form should hold for a type, so what the control shows is what is sent.
 * @param type The asset type.
 * @returns 'true' for Bool (its select shows true first), otherwise an empty string.
 */
export function defaultValueFor(type: AssetTypeName): string {
  return type === 'Bool' ? 'true' : '';
}

/**
 * A unique React key for an asset row: a tenant default and a project override share a name.
 * @param a The row's name and project id.
 * @returns A key that differs between scopes.
 */
export function assetRowKey(a: { name: string; projectId: string | null }): string {
  return `${a.projectId ?? 'tenant'}::${a.name}`;
}
