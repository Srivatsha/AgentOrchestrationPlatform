/**
 * File: DetailsStep.tsx
 * Added 2026-11-19 (build-connection-wizard). Step 2 of the wizard: the Details form, DRAWN FROM THE TYPE'S FORM SCHEMA
 * (name, description, address, a credential picked by name, and whatever else the type's engine declares), so a new
 * data engine adds its form with no wizard code. Field types: text, url, integer, select, boolean and credential-scope
 * (a picker over `GET /api/v1/credential-scopes`; the value is a scope NAME, and the secret stays in the vault: there is
 * no secret field anywhere). When a scope is picked, a note says where the credential goes (only to the destination of the connection a second person approves; there is no allowed-hosts list). For
 * an HTTP type a picked credential also asks how it is sent (bearer token, basic, or an API key header), which becomes
 * the generated definition's auth block. The type is read only here: a short read-only note says the connection only
 * reads data.  Part B: a data engine's adapter (`typeAdapters.ts`) decides which fields show for the values chosen (the custom cost
 * limit only with Custom), tags a label ("Development only"), and names the credential target type and the no-credential text.
 * `Field` is exported so a saved connection's Details tab draws the same schema-driven controls.
 * Updated 2026-11-26 (build-browser-connection-wizard): for Browser, SQL Server and Mailbox the credential-scope field is not drawn here (the Sign-in step
 * asks for the login), a select can show plain option words, and an adapter can group fields (Browser: the Evidence switches in one fieldset).
 */
import { useId } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectionFormField, ConnectionTypeCard } from '@/shared/api/IConnectionWizardClient';
import { Alert, ReadOnlyNote } from '@/shared/ui';
import { TypeIcon } from '@/shared/ui/typeIcons/typeIcons';
import { useHubLoad } from '../../useHubLoad';
import { adapterFor } from './typeAdapters';
import { usesSignIn, type AuthChoice, type DetailsValues } from './wizardModel';

/**
 * One field of the schema.
 * @param props The field, its value, its problem (when the form was submitted wrong), the change callback and the scope names for a credential picker.
 * @returns A labelled control with its help text and required note.
 */
export function Field({
  field,
  value,
  problem,
  onChange,
  scopes,
  label,
  noScopeLabel = 'None (an open API)',
  disabled = false,
  optionLabel,
}: {
  field: ConnectionFormField;
  value: string;
  problem?: string;
  onChange(value: string): void;
  scopes: readonly { scopeName: string; isBound: boolean }[] | null;
  /** Overrides the schema's label (an adapter's tag such as "Development only"). */
  label?: string;
  /** The credential picker's no-credential option text. */
  noScopeLabel?: string;
  /** Draws the control read-only (a frozen revision). */
  disabled?: boolean;
  /** Words a select option (Browser: "One per run"); the option value is still what is stored. */
  optionLabel?(option: string): string;
}) {
  const id = useId();
  const help = field.helpText ? `${id}-help` : undefined;
  const err = problem ? `${id}-err` : undefined;
  const describedBy = [help, err].filter(Boolean).join(' ') || undefined;
  let control;
  if (field.type === 'credential-scope') {
    control =
      scopes === null ? (
        <input id={id} className="field-input" value={value} maxLength={40} disabled={disabled} onChange={(e) => onChange(e.target.value)} aria-describedby={describedBy} />
      ) : (
        <select id={id} className="field-input" value={value} disabled={disabled} onChange={(e) => onChange(e.target.value)} aria-describedby={describedBy}>
          <option value="">{noScopeLabel}</option>
          {scopes.map((s) => (
            <option key={s.scopeName} value={s.scopeName}>
              {s.scopeName}
            </option>
          ))}
        </select>
      );
  } else if (field.type === 'select') {
    control = (
      <select id={id} className="field-input" value={value} disabled={disabled} onChange={(e) => onChange(e.target.value)} aria-describedby={describedBy}>
        {!field.required && !field.defaultValue && <option value="">None</option>}
        {(field.options ?? []).map((o) => (
          <option key={o} value={o}>
            {optionLabel ? optionLabel(o) : o}
          </option>
        ))}
      </select>
    );
  } else if (field.type === 'boolean') {
    control = <input id={id} type="checkbox" checked={value === 'true'} disabled={disabled} onChange={(e) => onChange(e.target.checked ? 'true' : 'false')} aria-describedby={describedBy} />;
  } else {
    control = (
      <input
        id={id}
        className="field-input"
        type={field.type === 'integer' ? 'number' : field.type === 'url' ? 'url' : 'text'}
        inputMode={field.type === 'integer' ? 'numeric' : undefined}
        value={value}
        required={field.required}
        disabled={disabled}
        aria-invalid={problem ? true : undefined}
        aria-describedby={describedBy}
        onChange={(e) => onChange(e.target.value)}
      />
    );
  }
  return (
    <div className={field.type === 'boolean' ? 'flex items-center gap-2' : ''}>
      <label className="field-label" htmlFor={id}>
        {label ?? field.label}
      </label>
      {field.required && <span className="ml-1 text-xs text-ink-muted">required</span>}
      {control}
      {field.helpText && (
        <p id={help} className="mt-1 text-xs text-ink-muted">
          {field.helpText}
        </p>
      )}
      {problem && (
        <p id={err} role="alert" className="mt-1 text-xs text-danger">
          {problem}
        </p>
      )}
    </div>
  );
}

/**
 * The Details step.
 * @param props The chosen card, the values, how a credential is sent, the problems to show, and the change callbacks.
 * @returns The type header, the read-only note, the schema form and the credential sign-in choice.
 * @remarks
 * Steps:
 * 1. Load the credential scopes once for the picker (a user who cannot read them gets a plain text box for the scope name; the server checks the name anyway).
 * 2. Draw each schema field by its type, in the schema's order.
 * 3. When a scope is picked, show where the credential goes (the binding rule).
 * 4. For an HTTP type with a picked scope, ask how the credential is sent.
 */
export function DetailsStep({
  card,
  values,
  auth,
  problems,
  onValues,
  onAuth,
}: {
  card: ConnectionTypeCard;
  values: DetailsValues;
  auth: AuthChoice;
  problems: Record<string, string>;
  onValues(values: DetailsValues): void;
  onAuth(auth: AuthChoice): void;
}) {
  const { credentialScopesClient } = useClients();
  const adapter = adapterFor(card);
  const targetType = adapter?.scopeTargetType ?? 'HttpApi';
  const signIn = usesSignIn(card);
  // A type with a Sign-in step picks its login there, so Details needs no scope list.
  const scopes = useHubLoad(() => (signIn ? Promise.resolve([]) : credentialScopesClient.list(targetType)), [credentialScopesClient, targetType, signIn]);
  const scopeList = scopes.state.status === 'ready' ? scopes.state.data : scopes.state.status === 'loading' ? [] : null;
  const fields = card.formSchema?.fields ?? [];
  const picked = (values.scope ?? '').trim();
  const pickedScope = signIn ? undefined : scopeList?.find((s) => s.scopeName === picked);
  const shown = fields.filter((f) => !(signIn && f.type === 'credential-scope') && (!adapter || adapter.isFieldVisible(f.name, values)));
  /** Draws one schema field in its grid cell. */
  const cell = (f: ConnectionFormField) => (
    <div key={f.name} className={f.name === 'description' || f.name === 'baseUrl' || f.name === 'startUrl' ? 'sm:col-span-2' : ''}>
      <Field field={f} label={adapter?.fieldLabel(f.name, f.label)} optionLabel={adapter?.optionLabel ? (o) => adapter.optionLabel!(f.name, o) : undefined} noScopeLabel={adapter?.noScopeLabel} value={values[f.name] ?? ''} problem={problems[f.name]} scopes={f.type === 'credential-scope' ? scopeList : null} onChange={(v) => onValues({ ...values, [f.name]: v })} />
    </div>
  );
  /** Splits the fields into plain cells and fieldset groups, keeping the schema order. */
  const blocks: { group: string | null; items: ConnectionFormField[] }[] = [];
  for (const f of shown) {
    const group = adapter?.fieldGroup?.(f.name) ?? null;
    const last = blocks[blocks.length - 1];
    if (group !== null && last && last.group === group) last.items.push(f);
    else if (group === null && last && last.group === null) last.items.push(f);
    else blocks.push({ group, items: [f] });
  }
  const authId = useId();

  return (
    <div className="flex flex-col gap-4" data-testid="details-step">
      <div className="flex items-center gap-2">
        <TypeIcon iconKey={card.iconKey} size={24} />
        <h3 className="font-display text-lg font-semibold text-ink">{card.displayName}</h3>
      </div>
      {adapter?.detailsNote !== null && <ReadOnlyNote>{adapter?.detailsNote ?? 'A connection only reads data. It can never change anything in the service it connects to.'}</ReadOnlyNote>}
      {blocks.map((b, i) =>
        b.group === null ? (
          <div key={`plain-${i}`} className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            {b.items.map(cell)}
          </div>
        ) : (
          <fieldset key={b.group} className="flex flex-col gap-2 rounded-md border border-line p-3">
            <legend className="px-1 text-xs font-semibold uppercase tracking-wide text-ink-muted">{b.group}</legend>
            {b.items.map(cell)}
          </fieldset>
        ),
      )}
      {adapter?.extraSection && <adapter.extraSection values={values} problems={problems} onValues={onValues} />}
      {pickedScope && (
        <Alert tone="info" title="Where this credential goes">
          {picked} is sent only to the destination of this connection, and only after a second person approves it. To try it before approval, use Run test on the Test step: it submits the draft first as 'still setting up'.
        </Alert>
      )}
      {picked !== '' && card.engine === 'HttpApi' && (
        <fieldset className="flex flex-col gap-2 rounded-md border border-line p-3">
          <legend className="px-1 text-xs font-semibold uppercase tracking-wide text-ink-muted">How the credential is sent</legend>
          <div className="flex flex-wrap items-end gap-3">
            <div>
              <label className="field-label" htmlFor={`${authId}-type`}>
                Sign-in style
              </label>
              <select id={`${authId}-type`} className="field-input" value={auth.type} onChange={(e) => onAuth({ ...auth, type: e.target.value as AuthChoice['type'] })}>
                <option value="bearer">Bearer token</option>
                <option value="basic">User name and password (basic)</option>
                <option value="apiKey">API key in a header</option>
              </select>
            </div>
            {auth.type === 'apiKey' && (
              <div>
                <label className="field-label" htmlFor={`${authId}-header`}>
                  Header name
                </label>
                <input id={`${authId}-header`} className="field-input" value={auth.headerName} maxLength={100} onChange={(e) => onAuth({ ...auth, headerName: e.target.value })} />
              </div>
            )}
          </div>
          <p className="text-xs text-ink-muted">This only says where the platform puts the secret. The secret itself stays in the vault and is never shown here.</p>
        </fieldset>
      )}
    </div>
  );
}
