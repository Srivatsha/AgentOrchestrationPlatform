/**
 * File: assetValidation.ts
 * Added 2026-11-07 (build-console-module-fixes, G14). Client-side checks for the asset form, run
 * before anything is sent, so a bad value is stopped at the form with a message instead of being turned
 * into a silent default. The server still validates (400); this is the friendly first line.
 */
import type { AssetTypeName } from '../api/IAssetClient';

/** What the asset form holds, as the user typed it. */
export interface AssetFormValues {
  name: string;
  type: AssetTypeName;
  value: string;
  credentialTargetType: string;
  credentialScopeName: string;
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
 * 5. Text and Bool have no further rule.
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
