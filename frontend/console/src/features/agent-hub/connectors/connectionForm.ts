/**
 * File: connectionForm.ts
 * Added 2026-11-18 (build-connector-framework). Pure helpers behind the connection forms: the form values of one
 * revision, their checks (base URL shape, parameters against the definition's connection-parameters schema, a credential
 * target and scope given as NAMES together or not at all, the 1 to 1,000 record cap) and the conversion to the request
 * body. The credential is never a value here: there is no field that could hold one. The server re-checks everything
 * (base URL allow-list, secret-like content); these checks only save a round trip. No React and no I/O.
 * Updated 2026-11-19 (build-browser-engine): a parameter declared as an array of text (a Browser connection's outbound
 * hosts) is typed as a comma or space separated list and sent as an array.
 * Updated 2026-11-25 (build-destination-simplification, SE-D03): a Browser connection's `outboundHosts` is deprecated and
 * ignored by the platform; its field is marked "no effect" whatever the definition's stored description says. A stored
 * value is still kept, so an existing revision stays valid.
 */
import type { ConnectionRevisionInput, ConnectionRevisionRecord } from '@/shared/api/IConnectorFrameworkClient';

/** One connection parameter a definition asks for. */
export interface ParameterField {
  name: string;
  type: string;
  required: boolean;
  description: string;
  /** True when the platform ignores this parameter (it is shown as "no effect"). */
  deprecated?: boolean;
}

/** Parameters the platform no longer reads, with the sentence shown instead of the definition's description (SE-D03). */
export const DEPRECATED_PARAMETERS: Readonly<Record<string, string>> = {
  outboundHosts: "No effect: this setting is deprecated and ignored. Pages may reach any address except cloud metadata, link-local, the platform's own servers and loopback outside Development; network egress is your enterprise network's job.",
};

/** The form's values; every parameter is held as text and converted by type on submit. */
export interface RevisionFormValues {
  baseUrl: string;
  params: Record<string, string>;
  credentialTargetType: string;
  credentialScopeName: string;
  maxRecords: string;
}

/** Letters, digits and . _ : / - : the server's pointer shape for a target type and a scope name. */
/** The credential scope name rule the server enforces (SCOPE_NAME_INVALID): ASCII letters and digits with inner hyphens, 1 to 40 characters. */
export const SCOPE_NAME = /^[A-Za-z0-9]([A-Za-z0-9-]{0,38}[A-Za-z0-9])?$/;

/**
 * Checks a credential scope name against the server rule.
 * @param name The scope name as typed (trimmed here); empty is allowed (no credential).
 * @returns A plain-language problem, or null when empty or valid.
 */
export function scopeNameProblem(name: string): string | null {
  const n = name.trim();
  if (n === '' || SCOPE_NAME.test(n)) return null;
  return 'A credential scope name may use letters, digits and inner hyphens only, 1 to 40 characters, and cannot start or end with a hyphen.';
}

export const POINTER = /^[A-Za-z0-9._:/-]+$/;

/** The record cap the platform enforces per call. */
export const MAX_RECORDS_LIMIT = 1000;

/** Empty starting values for a new connection. */
export const EMPTY_REVISION: RevisionFormValues = { baseUrl: '', params: {}, credentialTargetType: '', credentialScopeName: '', maxRecords: String(MAX_RECORDS_LIMIT) };

/**
 * Builds form values from a stored revision.
 * @param r The revision, or undefined for a new connection.
 * @returns The values; parameter values become text.
 */
export function formFromRevision(r: ConnectionRevisionRecord | undefined): RevisionFormValues {
  if (!r) return EMPTY_REVISION;
  let params: Record<string, string> = {};
  try {
    const parsed: unknown = JSON.parse(r.parametersJson || '{}');
    if (typeof parsed === 'object' && parsed !== null && !Array.isArray(parsed)) {
      params = Object.fromEntries(Object.entries(parsed as Record<string, unknown>).map(([k, v]) => [k, typeof v === 'string' ? v : Array.isArray(v) && v.every((x) => typeof x === 'string') ? v.join(', ') : JSON.stringify(v)]));
    }
  } catch {
    params = {};
  }
  return {
    baseUrl: r.baseUrl,
    params,
    credentialTargetType: r.credentialTargetType ?? '',
    credentialScopeName: r.credentialScopeName ?? '',
    maxRecords: String(r.maxRecordsPerCall),
  };
}

/**
 * Lists the parameter fields to show: the definition's schema fields plus any stored key the schema does not name.
 * @param schemaFields Fields from the definition's connection-parameters schema.
 * @param values The current values.
 * @returns The fields, schema order first.
 */
export function fieldsFor(schemaFields: readonly ParameterField[], values: RevisionFormValues): ParameterField[] {
  const known = new Set(schemaFields.map((f) => f.name));
  const extra = Object.keys(values.params).filter((k) => !known.has(k)).map((name) => ({ name, type: 'string', required: false, description: '' }));
  return [...schemaFields, ...extra].map((f) => (f.name in DEPRECATED_PARAMETERS ? { ...f, required: false, description: DEPRECATED_PARAMETERS[f.name], deprecated: true } : f));
}

/**
 * Checks the form.
 * @param v The values.
 * @param fields The parameter fields.
 * @returns Plain-language problems; empty when the form can be sent.
 * @remarks Steps: base URL must be an http(s) URL (the server refuses http outside Development and Test); each required parameter filled and each typed parameter a valid number or boolean; credential target and scope both filled or both empty and shaped like names; the cap an integer from 1 to 1,000.
 */
export function validateRevision(v: RevisionFormValues, fields: readonly ParameterField[]): string[] {
  const problems: string[] = [];
  if (v.baseUrl.trim() === '') problems.push('Enter the base URL.');
  // http:// is let through here: the server allows it only where the platform permits plain http (Development and Test) and refuses it elsewhere with its own message.
  else if (!/^https?:\/\/[^\s/?#@]+(:\d+)?(\/[^\s?#]*)?$/i.test(v.baseUrl.trim())) problems.push('The base URL must start with https:// (http:// only in a development environment) and hold no spaces, user name, query or fragment.');
  for (const f of fields) {
    const raw = (v.params[f.name] ?? '').trim();
    if (raw === '') {
      if (f.required) problems.push(`Parameter "${f.name}" is required.`);
      continue;
    }
    if ((f.type === 'integer' && !/^-?\d+$/.test(raw)) || (f.type === 'number' && Number.isNaN(Number(raw)))) problems.push(`Parameter "${f.name}" must be a ${f.type === 'integer' ? 'whole number' : 'number'}.`);
    if (f.type === 'boolean' && raw !== 'true' && raw !== 'false') problems.push(`Parameter "${f.name}" must be true or false.`);
  }
  const hasTarget = v.credentialTargetType.trim() !== '';
  const hasScope = v.credentialScopeName.trim() !== '';
  if (hasTarget !== hasScope) problems.push('Credential target type and credential scope name must both be filled in, or both left empty.');
  if (hasTarget && hasScope && !POINTER.test(v.credentialTargetType.trim())) problems.push('Credential names may use letters, digits and . _ : / - only.');
  const scopeProblemText = scopeNameProblem(v.credentialScopeName);
  if (scopeProblemText) problems.push(scopeProblemText);
  const cap = Number(v.maxRecords);
  if (!/^\d+$/.test(v.maxRecords.trim()) || cap < 1 || cap > MAX_RECORDS_LIMIT) problems.push(`Max records per call must be a whole number from 1 to ${MAX_RECORDS_LIMIT.toLocaleString()}.`);
  return problems;
}

/**
 * Converts valid form values to the request body.
 * @param v The values (already checked).
 * @param fields The parameter fields, for the type of each value.
 * @returns The revision input; empty parameters are left out and empty credential names become null.
 */
export function toRevisionInput(v: RevisionFormValues, fields: readonly ParameterField[]): ConnectionRevisionInput {
  const parameters: Record<string, unknown> = {};
  for (const f of fields) {
    const raw = (v.params[f.name] ?? '').trim();
    if (raw === '') continue;
    parameters[f.name] = f.type === 'integer' || f.type === 'number' ? Number(raw) : f.type === 'boolean' ? raw === 'true' : f.type === 'array' ? raw.split(/[\s,]+/).filter((h) => h !== '') : raw;
  }
  return {
    baseUrl: v.baseUrl.trim(),
    parameters,
    credentialTargetType: v.credentialTargetType.trim() === '' ? null : v.credentialTargetType.trim(),
    credentialScopeName: v.credentialScopeName.trim() === '' ? null : v.credentialScopeName.trim(),
    maxRecordsPerCall: Number(v.maxRecords),
  };
}
