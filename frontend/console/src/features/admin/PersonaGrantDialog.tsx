/**
 * File: PersonaGrantDialog.tsx
 * Added 2026-11-13 (build-admin-users). The one dialog for granting or revoking a persona, shared by the
 * Users page (a fixed user) and the Personas page (choose a user by name). It replaces the pasted-GUID
 * input: users are picked by name and email from the Admin-only user list, and personas by name. Every
 * server refusal is shown as an error and never as success: 403 (not allowed), 409 `LastAdmin` (the last
 * Admin cannot be revoked) and anything else with the server's message. The server is the authority.
 */
import { useState } from 'react';
import { Dialog } from '@/shared/ui/Dialog';
import { Button } from '@/shared/ui';
import { useClients } from '@/shared/api/ClientProvider';
import { useAdminUsers } from './hooks/useAdminUsers';
import { ApiError } from '@/shared/api/errors';
import type { AdminUser } from '@/shared/api/IAdminUsersClient';
import type { Persona } from '@/shared/api/IPersonaClient';

/** Props of the dialog. */
export interface PersonaGrantDialogProps {
  /** Whether the dialog grants or revokes. */
  mode: 'assign' | 'revoke';
  /** Every persona, for the persona choice. */
  personas: Persona[];
  /** When set, the user is fixed (opened from a Users row) and no user choice is shown. */
  fixedUser?: AdminUser;
  /** Closes the dialog. */
  onClose(): void;
  /** Called after a change the server accepted, so the caller can refresh its lists. */
  onChanged(): void;
}

/**
 * Turns a failed grant or revoke into a short message a person can act on.
 * @param e The thrown value.
 * @param mode Whether the action was a grant or a revoke.
 * @returns The message to show in the dialog's alert.
 * @remarks
 * Steps:
 * 1. A 409 with code `LastAdmin` explains the last-Admin guard.
 * 2. A 403 says the caller is not allowed.
 * 3. Any other ApiError shows the server's message; anything else a generic line.
 */
export function describePersonaError(e: unknown, mode: 'assign' | 'revoke'): string {
  if (e instanceof ApiError && e.status === 409 && e.code === 'LastAdmin') {
    return 'Cannot revoke: this is the last Admin, and the tenant must keep at least one. Make someone else an Admin first.';
  }
  if (e instanceof ApiError && e.status === 403) {
    return `You are not allowed to ${mode === 'assign' ? 'grant' : 'revoke'} personas. Ask an Admin.`;
  }
  return e instanceof ApiError ? e.message : 'Failed to update the persona assignment.';
}

/**
 * The grant/revoke dialog.
 * @param props See `PersonaGrantDialogProps`.
 * @remarks
 * Steps:
 * 1. Load the user list only when no user is fixed.
 * 2. Offer the personas to grant, or for a revoke only those the chosen user holds.
 * 3. On submit call the persona client; success shows a status, reloads the user list and notifies the caller, failure shows `describePersonaError`.
 */
export function PersonaGrantDialog({ mode, personas, fixedUser, onClose, onChanged }: PersonaGrantDialogProps) {
  const { personaClient } = useClients();
  const { users, isLoading, error: usersError, refresh } = useAdminUsers('', !fixedUser);
  const [userId, setUserId] = useState(fixedUser?.userId ?? '');
  const [personaRoleId, setPersonaRoleId] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [formSuccess, setFormSuccess] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  const chosenUser = fixedUser ?? users.find((u) => u.userId === userId) ?? null;
  const choices =
    mode === 'revoke'
      ? personas.filter((p) => chosenUser?.personas.some((h) => h.personaRoleId === p.roleId))
      : personas.filter((p) => !chosenUser?.personas.some((h) => h.personaRoleId === p.roleId));

  /** Submits the grant or revoke and reports the outcome in the dialog. */
  async function handleSubmit() {
    setFormError(null);
    setFormSuccess(null);
    setSubmitting(true);
    try {
      if (mode === 'assign') {
        await personaClient.assign(userId, personaRoleId);
        setFormSuccess('Persona granted.');
      } else {
        await personaClient.revoke(userId, personaRoleId);
        setFormSuccess('Persona revoked.');
      }
      setPersonaRoleId('');
      refresh();
      onChanged();
    } catch (e) {
      setFormError(describePersonaError(e, mode));
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <Dialog title={mode === 'assign' ? 'Assign persona' : 'Revoke persona'} onClose={onClose}>
      <div className="flex flex-col gap-3">
        {fixedUser ? (
          <p className="text-sm text-ink">
            User: <strong>{fixedUser.displayName}</strong> <span className="text-ink-soft">({fixedUser.email})</span>
          </p>
        ) : (
          <div>
            <label className="field-label" htmlFor="persona-user">
              User
            </label>
            <select
              id="persona-user"
              className="field-input"
              value={userId}
              onChange={(e) => {
                setUserId(e.target.value);
                setPersonaRoleId('');
              }}
              disabled={isLoading || !!usersError}
              autoFocus
            >
              <option value="" disabled>
                {isLoading ? 'Loading users…' : 'Select a user…'}
              </option>
              {users.map((u) => (
                <option key={u.userId} value={u.userId}>
                  {u.displayName} ({u.email})
                </option>
              ))}
            </select>
            {usersError && (
              <p className="mt-1 text-sm text-danger" role="alert">
                Could not load users: {usersError.message}
              </p>
            )}
          </div>
        )}
        <div>
          <label className="field-label" htmlFor="persona-role-id">
            Persona
          </label>
          <select id="persona-role-id" className="field-input" value={personaRoleId} onChange={(e) => setPersonaRoleId(e.target.value)}>
            <option value="" disabled>
              {mode === 'revoke' && chosenUser && choices.length === 0 ? 'This user holds no personas' : 'Select a persona…'}
            </option>
            {choices.map((p) => (
              <option key={p.roleId} value={p.roleId}>
                {p.name}
              </option>
            ))}
          </select>
        </div>

        {formError && (
          <p className="text-sm text-danger" role="alert">
            {formError}
          </p>
        )}
        {formSuccess && (
          <p className="text-sm text-success" role="status">
            {formSuccess}
          </p>
        )}

        <div className="flex justify-end gap-2 pt-1">
          <Button onClick={onClose}>Close</Button>
          <Button variant={mode === 'revoke' ? 'danger' : 'primary'} disabled={!userId || !personaRoleId || submitting} onClick={handleSubmit}>
            {submitting ? 'Submitting…' : mode === 'assign' ? 'Grant persona' : 'Revoke persona'}
          </Button>
        </div>
      </div>
    </Dialog>
  );
}
