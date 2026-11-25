/**
 * File: RevisionFields.tsx
 * Added 2026-11-18 (build-connector-framework). The form fields of one connection revision, shared by the create dialog
 * and the draft editor: base URL, one field per parameter of the definition's connection-parameters schema (typed),
 * the credential target type and scope as NAMES, and the record cap (1 to 1,000). There is deliberately no field that
 * could hold a secret value: the credential is named here and resolved by the Credential Broker at run time.
 * Updated 2026-11-25 (SE-D03): a deprecated parameter (a Browser connection's outbound hosts) is labelled "(no effect)".
 */
import { useId } from 'react';
import { MAX_RECORDS_LIMIT, fieldsFor, scopeNameProblem, type ParameterField, type RevisionFormValues } from './connectionForm';

/**
 * The revision fields.
 * @param props The values, the schema's parameter fields, a change callback and whether the fields are disabled.
 * @returns The fieldset.
 */
export function RevisionFields({
  values,
  schemaFields,
  onChange,
  disabled = false,
}: {
  values: RevisionFormValues;
  schemaFields: readonly ParameterField[];
  onChange(next: RevisionFormValues): void;
  disabled?: boolean;
}) {
  const base = useId();
  const fields = fieldsFor(schemaFields, values);
  const set = (patch: Partial<RevisionFormValues>) => onChange({ ...values, ...patch });
  const scopeProblem = scopeNameProblem(values.credentialScopeName);
  return (
    <fieldset className="flex flex-col gap-3" disabled={disabled}>
      <div>
        <label className="field-label" htmlFor={`${base}-url`}>
          Base URL
        </label>
        <input id={`${base}-url`} className="field-input font-mono" placeholder="https://api.example.com/v1" value={values.baseUrl} onChange={(e) => set({ baseUrl: e.target.value })} />
        <p className="mt-1 text-xs text-ink-muted">https only, no user name, query or fragment. Cloud metadata, link-local and the platform&apos;s own addresses are always refused.</p>
      </div>
      {fields.length > 0 && (
        <div className="flex flex-col gap-3" data-testid="parameter-fields">
          <h4 className="text-sm font-medium text-ink">Parameters</h4>
          {fields.map((f) => (
            <div key={f.name}>
              <label className="field-label" htmlFor={`${base}-p-${f.name}`}>
                {`${f.name}${f.required ? ' (required)' : ''}${f.deprecated ? ' (no effect)' : ''}`}
              </label>
              {f.type === 'boolean' ? (
                <select id={`${base}-p-${f.name}`} className="field-input" value={values.params[f.name] ?? ''} onChange={(e) => set({ params: { ...values.params, [f.name]: e.target.value } })}>
                  <option value="">Not set</option>
                  <option value="true">true</option>
                  <option value="false">false</option>
                </select>
              ) : (
                <input id={`${base}-p-${f.name}`} className="field-input" inputMode={f.type === 'integer' || f.type === 'number' ? 'numeric' : undefined} value={values.params[f.name] ?? ''} onChange={(e) => set({ params: { ...values.params, [f.name]: e.target.value } })} />
              )}
              {f.description && <p className="mt-1 text-xs text-ink-muted">{f.description}</p>}
            </div>
          ))}
          <p className="text-xs text-ink-muted">Parameters are not for secrets: the server refuses a value that looks like one.</p>
        </div>
      )}
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <div>
          <label className="field-label" htmlFor={`${base}-target`}>
            Credential target type
          </label>
          <input id={`${base}-target`} className="field-input" placeholder="HttpApi" value={values.credentialTargetType} onChange={(e) => set({ credentialTargetType: e.target.value })} />
        </div>
        <div>
          <label className="field-label" htmlFor={`${base}-scope`}>
            Credential scope name
          </label>
          <input id={`${base}-scope`} className="field-input" value={values.credentialScopeName} aria-describedby={`${base}-scope-help`} aria-invalid={scopeProblem !== null} onChange={(e) => set({ credentialScopeName: e.target.value })} />
          <p id={`${base}-scope-help`} className="mt-1 text-xs text-ink-muted">Letters, digits and inner hyphens, 1 to 40 characters.</p>
          {scopeProblem && <p role="alert" className="mt-1 text-xs text-danger">{scopeProblem}</p>}
        </div>
      </div>
      <p className="text-xs text-ink-muted">The secret lives in the vault, never here. This only names the credential scope. Scope names are bound to your tenant. Leave both empty if the API needs no credential.</p>
      <div className="max-w-xs">
        <label className="field-label" htmlFor={`${base}-max`}>
          Max records per call (1 to 1,000)
        </label>
        <input id={`${base}-max`} className="field-input" inputMode="numeric" value={values.maxRecords} onChange={(e) => set({ maxRecords: e.target.value })} />
        <p className="mt-1 text-xs text-ink-muted">{`A tool can lower this, never raise it. The platform never returns more than ${MAX_RECORDS_LIMIT.toLocaleString()} records in one call.`}</p>
      </div>
    </fieldset>
  );
}
