/**
 * File: AddCapabilityDialog.tsx
 * Added 2026-12-02 (build-capabilities-17d). The "Add a capability" dialog of the agent's Capabilities and tools tab. Steps in the form:
 * the capability, then a connection of the matching engine, then the actions it may use. Everything it offers comes from the server:
 * the capability list (names, descriptions, actions, which actions change data, which are turned off, which capabilities are not available
 * yet, whether a connection or secure text is supported) from `GET /api/v1/capability-types`, the connections from the connections routes
 * (joined to their definition's engine), and the stored logins from the Credential assets. No capability or action name is written here.
 *
 * Rules shown to the person (the server enforces every one of them again on save):
 *  - read actions are ticked by default; actions that change data are labelled and unticked;
 *  - a turned-off action is never offered for a new pick (one a version already holds is shown marked "turned off" so it can be removed);
 *  - a capability that is not available is greyed out with the reason, and one the agent already uses cannot be added a second time
 *    (a capability uses one connection only), so it is greyed out too;
 *  - a capability with no connection (Calculate) shows no connection field;
 *  - a stored login ("Sign in with") is offered only for a capability that supports it, and only while the typing action is ticked;
 *  - when any action changes data, or a login is chosen, a notice says a second person must publish the version.
 * The dialog only builds the declaration and hands it to `onSave`; it never saves the agent. Refusals the server gave on the last save are
 * passed in and shown beside the field they belong to. Focus moves in on open, stays inside and returns on close (shared Dialog).
 */
import { useEffect, useId, useMemo, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { AgentCapability, CapabilityType } from '@/shared/api/ICapabilityTypesClient';
import { Alert, Button } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { SECURE_TEXT_OPERATION_KEY, secondPersonReasons, secondPersonSentence, type CapabilityField, isWriteOperation } from './capabilityWords';
import type { ConnectionChoice } from './useCapabilityData';

/** How the dialog was opened: a new capability, an existing one, or the helper that replaces an older style tool. */
export type AddCapabilityMode = 'add' | 'edit' | 'replace';

/** Props of {@link AddCapabilityDialog}. */
export interface AddCapabilityDialogProps {
  mode: AddCapabilityMode;
  /** The server's capability list. */
  types: readonly CapabilityType[];
  /** The tenant's connections with their engines. */
  connections: readonly ConnectionChoice[];
  /** False when the connections could not be read (the dialog says so instead of offering an empty list as if there were none). */
  connectionsReadable: boolean;
  /** The agent's other declarations (for edit: all except the one edited), so a second one for the same capability is blocked. */
  others: readonly AgentCapability[];
  /** Pre-fill: the declaration being edited, or what the helper worked out from an older style tool. */
  initial?: Partial<AgentCapability>;
  /** The agent's project, to offer only the stored logins of that project and the shared ones. */
  agentProjectId: string | null;
  /** The older style tool being replaced (replace mode), named in the heading note. */
  replacingToolLabel?: string;
  /** Refusals the server gave for this declaration on the last save, by field. */
  refusals?: Partial<Record<CapabilityField, string[]>>;
  /** Called with the finished declaration. The caller puts it in the draft; nothing is saved here. */
  onSave(capability: AgentCapability): void;
  onClose(): void;
}

/** Compares engine names the way the server does for display (case does not matter here; the server re-checks). */
const sameEngine = (a: string | null, b: string | null): boolean => a !== null && b !== null && a.toLowerCase() === b.toLowerCase();

/**
 * The dialog.
 * @param props See {@link AddCapabilityDialogProps}.
 * @returns A modal form.
 * @remarks
 * Steps:
 * 1. Start from `initial`, else the first capability that is available and not yet on the agent. Tick the read, enabled actions unless `initial` gives the actions.
 * 2. Changing the capability resets the connection (kept only if it is still of the right engine, or the only choice), the actions and the login.
 * 3. Offer connections of the capability's engine that are usable; offer actions that are enabled (plus any the declaration already holds, marked turned off).
 * 4. Offer stored logins (Credential assets of this project or shared, matching the connection's login) only when the capability supports it and the typing action is ticked.
 * 5. Add is enabled when a capability that can still be added is chosen, a connection is chosen when one is needed, and at least one action is ticked. It builds the declaration and calls `onSave`.
 */
export function AddCapabilityDialog({ mode, types, connections, connectionsReadable, others, initial, agentProjectId, replacingToolLabel, refusals = {}, onSave, onClose }: AddCapabilityDialogProps) {
  const id = useId();
  const { assetClient } = useClients();
  const taken = (key: string) => others.some((o) => o.capabilityKey === key);
  const selectable = (t: CapabilityType) => t.isAvailable && !taken(t.key);
  const firstChoice = types.find(selectable)?.key ?? '';
  const [capabilityKey, setCapabilityKey] = useState<string>(initial?.capabilityKey ?? firstChoice);
  const type = types.find((t) => t.key === capabilityKey);
  const [connectionId, setConnectionId] = useState<string>(initial?.connectionId ?? '');
  const [operations, setOperations] = useState<string[]>(() => initial?.allowedOperations ?? defaultOperations(types.find((t) => t.key === (initial?.capabilityKey ?? firstChoice))));
  const [secureText, setSecureText] = useState<string>(initial?.secureTextAssetName ?? '');
  const [assets, setAssets] = useState<AssetSummary[] | null>(null);
  /** Actions the declaration already held when the dialog opened (so a turned-off one can still be seen and removed). */
  const held = useMemo(() => new Set(initial?.allowedOperations ?? []), [initial]);

  const choices = useMemo(() => (type?.requiresConnection ? connections.filter((c) => c.isUsable && sameEngine(c.engine, type.engine)) : []), [connections, type]);
  // A connection the declaration already names stays selectable even if it is no longer usable, so the person sees what is wrong with it.
  const heldConnection = connections.find((c) => c.connectionId === connectionId);
  const connectionOptions = heldConnection && !choices.includes(heldConnection) ? [heldConnection, ...choices] : choices;

  // When exactly one connection fits, choose it for the person.
  useEffect(() => {
    if (type?.requiresConnection && connectionId === '' && choices.length === 1) setConnectionId(choices[0].connectionId);
  }, [type, choices, connectionId]);

  const typingTicked = operations.includes(SECURE_TEXT_OPERATION_KEY);
  const showSecureText = type?.supportsSecureText === true && typingTicked;
  useEffect(() => {
    if (!showSecureText || assets !== null) return undefined;
    let cancelled = false;
    assetClient
      .listAssets()
      .then((list) => {
        if (!cancelled) setAssets(list);
      })
      .catch(() => {
        if (!cancelled) setAssets([]);
      });
    return () => {
      cancelled = true;
    };
  }, [showSecureText, assets, assetClient]);

  const connection = connections.find((c) => c.connectionId === connectionId);
  const logins = useMemo(() => {
    const pairKnown = connection?.credentialTargetType != null && connection?.credentialScopeName != null;
    return (assets ?? []).filter(
      (a) =>
        a.assetTypeName === 'Credential' &&
        (a.projectId === null || a.projectId === agentProjectId) &&
        (!pairKnown || (a.credentialTargetType === connection?.credentialTargetType && a.credentialScopeName === connection?.credentialScopeName)),
    );
  }, [assets, connection, agentProjectId]);

  /** Changes the capability and resets what depended on it. */
  function chooseCapability(key: string) {
    const next = types.find((t) => t.key === key);
    setCapabilityKey(key);
    setOperations(defaultOperations(next));
    setSecureText('');
    const keep = next?.requiresConnection === true && connections.some((c) => c.connectionId === connectionId && sameEngine(c.engine, next.engine));
    if (!keep) setConnectionId('');
  }

  /** Ticks or unticks one action; unticking the typing action also drops the login (it only goes with typing). */
  function toggle(key: string) {
    const next = operations.includes(key) ? operations.filter((k) => k !== key) : [...operations, key];
    setOperations(next);
    if (!next.includes(SECURE_TEXT_OPERATION_KEY)) setSecureText('');
  }

  const shownOperations = (type?.operations ?? []).filter((o) => o.isEnabled || held.has(o.key));
  const readOps = shownOperations.filter((o) => !isWriteOperation(o));
  const writeOps = shownOperations.filter((o) => isWriteOperation(o));
  const ordered = type ? type.operations.filter((o) => operations.includes(o.key)).map((o) => o.key) : [];
  const unknownTicked = operations.filter((k) => !(type?.operations ?? []).some((o) => o.key === k));
  const blocked = type !== undefined && taken(type.key);
  const connectionMissing = type?.requiresConnection === true && connectionId === '';
  const canAdd = type !== undefined && type.isAvailable && !blocked && !connectionMissing && operations.length > 0;
  const draft: AgentCapability | null = type
    ? { capabilityKey: type.key, connectionId: type.requiresConnection ? connectionId : null, allowedOperations: [...ordered, ...unknownTicked], secureTextAssetName: showSecureText && secureText !== '' ? secureText : null }
    : null;
  const sentence = draft ? secondPersonSentence(secondPersonReasons([draft], types)) : null;

  const heading = mode === 'add' ? 'Add a capability' : mode === 'edit' ? 'Edit capability' : 'Replace with a capability';
  const fieldErrors = (field: CapabilityField) =>
    (refusals[field] ?? []).length > 0 ? (
      <ul id={`${id}-${field}-errors`} role="alert" className="mt-1 list-disc pl-5 text-xs text-danger" data-testid={`refusal-${field}`}>
        {(refusals[field] ?? []).map((m) => (
          <li key={m}>{m}</li>
        ))}
      </ul>
    ) : null;
  const describedBy = (field: CapabilityField, hint?: string) => [(refusals[field] ?? []).length > 0 ? `${id}-${field}-errors` : null, hint ?? null].filter(Boolean).join(' ') || undefined;

  return (
    <Dialog title={heading} onClose={onClose} widthClass="max-w-xl">
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          if (canAdd && draft) onSave(draft);
        }}
      >
        {mode === 'replace' && replacingToolLabel && (
          <p className="text-sm text-ink-soft" data-testid="replace-note">
            {`Replacing the older style tool "${replacingToolLabel}". Adding the capability takes the tool off this draft. Nothing is saved or published until you save the draft.`}
          </p>
        )}
        {fieldErrors('general')}

        <div>
          <label className="field-label" htmlFor={`${id}-capability`}>
            Capability
          </label>
          <select id={`${id}-capability`} className="field-input" value={capabilityKey} aria-describedby={describedBy('capability', type ? `${id}-capability-hint` : undefined)} disabled={mode === 'edit'} onChange={(e) => chooseCapability(e.target.value)}>
            {capabilityKey === '' && <option value="">Nothing left to add</option>}
            {types.map((t) => (
              <option key={t.key} value={t.key} disabled={!selectable(t) && t.key !== capabilityKey}>
                {!t.isAvailable ? `${t.name} (not available yet)` : taken(t.key) ? `${t.name} (already added)` : t.name}
              </option>
            ))}
          </select>
          {type && (
            <p id={`${id}-capability-hint`} className="field-hint">
              {!type.isAvailable ? 'This capability is not available on this platform yet, so it cannot be added.' : type.description}
            </p>
          )}
          {fieldErrors('capability')}
        </div>

        {blocked && (
          <Alert tone="warning" title="Already on this agent">
            {`${type?.name} is already on this agent. A capability can use one connection only, so edit the existing one, or remove it first.`}
          </Alert>
        )}

        {type?.requiresConnection && (
          <div>
            <label className="field-label" htmlFor={`${id}-connection`}>
              {`Connection (approved ${type.name} connections)`}
            </label>
            <select id={`${id}-connection`} className="field-input" value={connectionId} aria-describedby={describedBy('connection')} onChange={(e) => setConnectionId(e.target.value)}>
              <option value="">{connectionOptions.length === 0 ? 'No connection to choose' : 'Choose a connection'}</option>
              {connectionOptions.map((c) => (
                <option key={c.connectionId} value={c.connectionId}>
                  {c.isUsable ? c.name : `${c.name} (archived or not approved)`}
                </option>
              ))}
            </select>
            {!connectionsReadable ? (
              <p className="field-hint">Your connections could not be read, so none can be offered. Try again, or ask someone who can see connections.</p>
            ) : connectionOptions.length === 0 ? (
              <p className="field-hint" data-testid="no-connections">{`There is no approved ${type.name} connection yet. Create and approve one under Connections first.`}</p>
            ) : null}
            {fieldErrors('connection')}
          </div>
        )}
        {type && !type.requiresConnection && (
          <p className="text-sm text-ink-soft" data-testid="no-connection-note">
            This capability needs no connection.
          </p>
        )}

        {type && (
          <fieldset className="flex flex-col gap-2" aria-describedby={describedBy('operations')}>
            <legend className="field-label">Actions the agent may use</legend>
            <div className="grid grid-cols-1 gap-x-4 gap-y-1 sm:grid-cols-2">
              {[...readOps, ...writeOps].map((o) => {
                const write = isWriteOperation(o);
                return (
                  <label key={o.key} className="flex items-start gap-2 text-sm" title={o.description}>
                    <input type="checkbox" className="mt-0.5" checked={operations.includes(o.key)} onChange={() => toggle(o.key)} />
                    <span>
                      {o.name}
                      {write && <span className="ml-2 rounded-sm bg-warning-tint px-1.5 py-0.5 text-xs font-semibold text-warning">Changes data</span>}
                      {!o.isEnabled && <span className="ml-2 rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs text-ink-soft">turned off</span>}
                    </span>
                  </label>
                );
              })}
            </div>
            {fieldErrors('operations')}
          </fieldset>
        )}

        {showSecureText && (
          <div>
            <label className="field-label" htmlFor={`${id}-login`}>
              Sign in with (optional)
            </label>
            <select id={`${id}-login`} className="field-input" value={secureText} aria-describedby={describedBy('secureText', `${id}-login-hint`)} onChange={(e) => setSecureText(e.target.value)}>
              <option value="">None</option>
              {secureText !== '' && !logins.some((a) => a.name === secureText) && <option value={secureText}>{secureText}</option>}
              {logins.map((a) => (
                <option key={`${a.projectId ?? 'shared'}-${a.name}`} value={a.name}>
                  {a.projectId === null ? `${a.name} (shared Credential asset)` : `${a.name} (Credential asset)`}
                </option>
              ))}
            </select>
            <p id={`${id}-login-hint`} className="field-hint">
              You choose the login here. The agent never sees or picks it.
            </p>
            {fieldErrors('secureText')}
          </div>
        )}

        {sentence && (
          <Alert tone="warning">
            <span data-testid="dialog-second-person">
              <strong>{sentence.lead}</strong> {sentence.rest}
            </span>
          </Alert>
        )}

        <div className="flex justify-end gap-2">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" disabled={!canAdd}>
            {mode === 'edit' ? 'Save' : mode === 'replace' ? 'Replace' : 'Add'}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}

/**
 * The actions ticked when a capability is first chosen.
 * @param type The capability type, or undefined.
 * @returns The keys of its enabled read actions, in the server's order. Actions that change data start unticked.
 */
export function defaultOperations(type: CapabilityType | undefined): string[] {
  return (type?.operations ?? []).filter((o) => o.isEnabled && !isWriteOperation(o)).map((o) => o.key);
}
