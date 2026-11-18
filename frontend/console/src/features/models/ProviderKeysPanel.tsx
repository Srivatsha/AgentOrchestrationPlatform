/**
 * File: ProviderKeysPanel.tsx
 * Added 2026-11-12 (build-llm-provider-settings). Per-provider API key slots for one scope: a project's own
 * keys, or the tenant default keys. Keys are WRITE-ONLY: this panel shows only "Set" / "Not set", the last 4
 * characters, when it was last changed and the storage kind, never the key.
 * SECURITY rules this file keeps:
 * - the key field is an UNCONTROLLED password input, so no React state ever holds the key; the value is read
 *   from the element at submit, the element is cleared at once, and the string lives only in the request body;
 * - no reveal or copy control, `autoComplete="new-password"`, no key in a URL, storage, log or error text;
 * - the server answer carries metadata only, and a failure message never repeats the key.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { KeyStorageNotConfiguredError, type ProviderKeyList, type ProviderKeyMetadata } from '@/shared/api/ILlmSettingsClient';
import { Alert, Button, ReadOnlyNote } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { IconTrash } from '@/shared/ui/icons';
import { Link } from 'react-router-dom';

/** Where the panel's keys live. */
export type KeyScope = { kind: 'tenant' } | { kind: 'project'; projectId: string };

/** Whether `value` is an acceptable key shape (16-512 characters, no whitespace); the message never contains the value. */
export function keyShapeError(value: string): string | null {
  if (value.length < 16 || value.length > 512) return 'A provider key is between 16 and 512 characters.';
  if (/\s/.test(value)) return 'A provider key cannot contain spaces or line breaks.';
  return null;
}

/** Fixed copy for a delete refused with 409 KeyStorageNotConfigured. Never built from server text (no detail, title or path). */
export const VAULT_DELETE_REFUSED =
  "This key is kept in Vault, and Vault isn't set up on this server, so it can't be deleted here. Ask an administrator to configure Vault on this server, then try again.";

/** Fixed copy for a replace refused with 409 KeyStorageNotConfigured. Never built from server text (no detail, title or path). */
export const VAULT_REPLACE_REFUSED =
  "This key is kept in Vault, and Vault isn't set up on this server, so it can't be replaced here. Ask an administrator to configure Vault on this server, then try again.";

/** Formats an ISO timestamp for a "last changed" cell. */
function formatChanged(iso: string | null): string {
  if (!iso) return '';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '' : d.toLocaleString();
}

/**
 * One provider's row: status, last 4, date and the write-only key field.
 * @param props The metadata, whether the user may change it and whether storage can accept a key.
 * @remarks
 * Steps:
 * 1. Read the typed key from the uncontrolled input at submit, then clear the input before sending.
 * 2. Check its shape; show a value-free message when it is wrong.
 * 3. Hand it to `onSet` (the request body is its only destination).
 */
function KeyRow({
  meta,
  canChange,
  storageConfigured,
  busy,
  onSet,
  onDelete,
}: {
  meta: ProviderKeyMetadata;
  canChange: boolean;
  storageConfigured: boolean;
  busy: boolean;
  onSet(providerId: string, apiKey: string): void;
  onDelete(providerId: string): void;
}) {
  const inputRef = useRef<HTMLInputElement>(null);
  const [shapeError, setShapeError] = useState<string | null>(null);
  const inputId = `key-${meta.providerId}`;

  /** Reads, validates and submits the typed key, clearing the field first so it never lingers in the DOM. */
  function submit() {
    const el = inputRef.current;
    if (!el) return;
    const typed = el.value;
    const problem = keyShapeError(typed);
    if (problem) {
      setShapeError(problem);
      return;
    }
    el.value = '';
    setShapeError(null);
    onSet(meta.providerId, typed);
  }

  return (
    <tr>
      <td className="font-medium">{meta.providerId}</td>
      <td>
        <span className={meta.isSet ? 'font-medium text-success' : 'text-ink-soft'}>{meta.isSet ? 'Set' : 'Not set'}</span>
      </td>
      <td className="font-mono text-ink-soft">{meta.isSet && meta.last4 ? `…${meta.last4}` : ''}</td>
      <td className="text-ink-soft">{meta.isSet ? formatChanged(meta.updatedAt) : ''}</td>
      <td className="text-ink-soft">{meta.isSet ? (meta.storageKind ?? '') : ''}</td>
      <td>
        {canChange && (
          <form
            className="flex items-center gap-2"
            onSubmit={(e) => {
              e.preventDefault();
              submit();
            }}
          >
            <label className="sr-only" htmlFor={inputId}>
              {`${meta.providerId} API key`}
            </label>
            <input
              id={inputId}
              ref={inputRef}
              type="password"
              className="field-input max-w-xs"
              autoComplete="new-password"
              spellCheck={false}
              placeholder={meta.isSet ? 'Paste a new key to replace' : 'Paste a key'}
              disabled={!storageConfigured || busy}
              aria-invalid={shapeError ? true : undefined}
              aria-describedby={shapeError ? `${inputId}-err` : undefined}
            />
            <Button type="submit" size="sm" variant="primary" disabled={!storageConfigured || busy}>
              {meta.isSet ? 'Replace' : 'Set key'}
            </Button>
            {meta.isSet && (
              <Button size="sm" variant="danger-text" aria-label={`Delete ${meta.providerId} key`} disabled={busy} onClick={() => onDelete(meta.providerId)}>
                <IconTrash size={14} />
                Delete
              </Button>
            )}
          </form>
        )}
        {shapeError && (
          <p id={`${inputId}-err`} className="mt-1 text-xs text-danger" role="alert">
            {shapeError}
          </p>
        )}
      </td>
    </tr>
  );
}

/**
 * The key slots panel for a tenant or a project.
 * @param props `scope` picks the endpoints; `canChange` is whether the user may set or delete (read-only otherwise).
 * @remarks
 * Steps:
 * 1. Load the slot list for the scope (metadata only); a 403 shows a clear "not allowed" state, any other failure an alert.
 * 2. When `storageConfigured` is false, explain it, link the help page and disable the key fields.
 * 3. Set: PUT the key, then replace that row with the returned metadata. A storage refusal shows the not-configured note.
 * 4. Delete: confirm first (owner rule for destructive actions), then DELETE and mark the row not set.
 * 5. A 409 KeyStorageNotConfigured on delete, or on replacing a key that is already set, shows fixed Vault copy only.
 */
export function ProviderKeysPanel({ scope, canChange }: { scope: KeyScope; canChange: boolean }) {
  const { llmSettingsClient } = useClients();
  const [list, setList] = useState<ProviderKeyList | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [storageRefused, setStorageRefused] = useState(false);
  const [busy, setBusy] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const projectId = scope.kind === 'project' ? scope.projectId : null;

  const load = useCallback(() => {
    setLoading(true);
    setError(null);
    const request = projectId ? llmSettingsClient.listProjectKeys(projectId) : llmSettingsClient.listTenantKeys();
    return request
      .then(setList)
      .catch((e: unknown) => setError(e instanceof ApiError ? e : new ApiError('Failed to load the keys.', null, 'unknown')))
      .finally(() => setLoading(false));
  }, [llmSettingsClient, projectId]);

  useEffect(() => {
    void load();
  }, [load]);

  /** Replaces one row of the list with fresh metadata. */
  function applyMeta(meta: ProviderKeyMetadata) {
    setList((prev) => (prev ? { ...prev, keys: prev.keys.map((k) => (k.providerId === meta.providerId ? meta : k)) } : prev));
  }

  /** Sends a key; on success shows the returned metadata, on failure a value-free message. */
  async function handleSet(providerId: string, apiKey: string) {
    setBusy(true);
    setActionError(null);
    setNotice(null);
    try {
      const meta =
        projectId !== null ? await llmSettingsClient.setProjectKey(projectId, providerId, apiKey) : await llmSettingsClient.setTenantKey(providerId, apiKey);
      applyMeta(meta);
      setStorageRefused(false);
      setNotice(`The ${providerId} key was saved. It cannot be viewed again.`);
    } catch (e) {
      if (e instanceof KeyStorageNotConfiguredError) {
        // Replacing a key that is already stored: the server has storage, just not the kind that holds this key.
        if (list?.keys.some((k) => k.providerId === providerId && k.isSet)) setActionError(VAULT_REPLACE_REFUSED);
        else setStorageRefused(true);
      } else if (e instanceof ApiError && e.kind === 'forbidden') setActionError('You are not allowed to change this key.');
      else setActionError(`Could not save the ${providerId} key${e instanceof ApiError ? `: ${e.message}` : '.'}`);
    } finally {
      setBusy(false);
    }
  }

  /** Deletes a key after confirmation and marks its row not set. */
  async function handleDelete(providerId: string) {
    setBusy(true);
    setActionError(null);
    setNotice(null);
    try {
      if (projectId !== null) await llmSettingsClient.deleteProjectKey(projectId, providerId);
      else await llmSettingsClient.deleteTenantKey(providerId);
      applyMeta({ providerId, isSet: false, last4: null, updatedAt: null, updatedByUserId: null, storageKind: null });
      setNotice(`The ${providerId} key was deleted.`);
    } catch (e) {
      if (e instanceof KeyStorageNotConfiguredError) {
        setActionError(VAULT_DELETE_REFUSED);
      } else if (e instanceof ApiError && e.kind === 'not-found') {
        applyMeta({ providerId, isSet: false, last4: null, updatedAt: null, updatedByUserId: null, storageKind: null });
      } else {
        setActionError(`Could not delete the ${providerId} key${e instanceof ApiError ? `: ${e.message}` : '.'}`);
      }
    } finally {
      setBusy(false);
      setConfirmDelete(null);
    }
  }

  if (loading) return <p className="text-sm text-ink-soft">Loading keys…</p>;
  if (error?.kind === 'forbidden') {
    return <ReadOnlyNote>{scope.kind === 'project' ? 'Only an Admin or an owner of this project can see its AI keys.' : 'Only an Admin can see the tenant default keys.'}</ReadOnlyNote>;
  }
  if (error) return <Alert tone="danger">{error.message}</Alert>;
  if (!list) return null;

  const noStorage = !list.storageConfigured || storageRefused;
  return (
    <div className="flex flex-col gap-3">
      <p className="text-sm text-ink-soft">
        Keys are write-only. After you save one, only whether it is set, its last four characters and when it changed are shown; it cannot be viewed or copied.{' '}
        <Link to="/help/models#provider-keys" className="text-accent hover:underline">
          How keys work
        </Link>
      </p>
      {noStorage && (
        <Alert tone="warning" title="Key storage is not configured">
          This server has neither Vault nor a key-encryption key, so a key cannot be stored and setting one is disabled. Ask the person who runs the platform to configure key storage.{' '}
          <Link to="/help/models#provider-keys" className="text-accent hover:underline">
            Read how
          </Link>
        </Alert>
      )}
      {!canChange && <ReadOnlyNote>You can see which keys are set, but your personas do not allow changing them.</ReadOnlyNote>}
      {actionError && <Alert tone="danger">{actionError}</Alert>}
      {notice && <Alert tone="success">{notice}</Alert>}
      <div className="overflow-x-auto rounded-md border border-line bg-surface">
        <table className="data-table">
          <caption className="sr-only">{scope.kind === 'project' ? 'Project provider keys' : 'Tenant default provider keys'}</caption>
          <thead>
            <tr>
              <th scope="col">Provider</th>
              <th scope="col">Status</th>
              <th scope="col">Last 4</th>
              <th scope="col">Last changed</th>
              <th scope="col">Storage</th>
              <th scope="col">{canChange ? 'Set or replace' : ''}</th>
            </tr>
          </thead>
          <tbody>
            {list.keys.map((k) => (
              <KeyRow key={k.providerId} meta={k} canChange={canChange} storageConfigured={!noStorage} busy={busy} onSet={handleSet} onDelete={setConfirmDelete} />
            ))}
          </tbody>
        </table>
      </div>
      {confirmDelete && (
        <ConfirmDialog title="Delete key" confirmLabel="Delete" tone="danger" busy={busy} onConfirm={() => handleDelete(confirmDelete)} onCancel={() => setConfirmDelete(null)}>
          Delete the <strong className="text-ink">{confirmDelete}</strong> key? Calls that depend on it will fail until a key is set again.
        </ConfirmDialog>
      )}
    </div>
  );
}
