/**
 * File: PersonasPage.tsx
 * The Personas module -- the highest-blast-radius module in this app
 * (component-technical-specification.md §1's addendum). Lists every persona and what it grants,
 * and lets an authorized caller assign/revoke a persona for a user. Every mutating action here
 * re-validates server-side (build-identity-access-service's IPersonaAssignmentService); a 403 or
 * the last-Admin guard's 409 both surface as real, visible error states, never a silent no-op.
 *
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader, Toolbar and the shared Button; the revoke submit is the danger button.
 *
 * Updated 2026-11-08 (build-console-permission-gating): Assign and Revoke each show only when the permission matrix allows `persona.assign` / `persona.revoke`; with neither, a read-only note shows.
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/personas`).
 */
import { useState } from 'react';
import { usePersonas } from '../hooks/usePersonas';
import { useClients } from '../clients/ClientProvider';
import { Button, PageHeader, ReadOnlyNote, Toolbar } from '../components/ui';
import { Dialog } from '../components/Dialog';
import { IconLock, IconPersonas } from '../components/icons';
import { ApiError } from '../api/errors';
import { useCanDo, useIsReadOnly } from '../auth/permissionMatrix';

/**
 * The Personas page: every persona and what it grants, plus Assign and Revoke for those allowed.
 * @remarks
 * Steps:
 * 1. Load the personas and read the two action permissions from the matrix.
 * 2. Show the toolbar buttons the user is allowed; with none allowed, show a read-only note.
 * 3. A dialog (assign or revoke mode) submits through `handleSubmit`; the server re-checks.
 */
export function PersonasPage() {
  const { personas, isLoading, error, refresh } = usePersonas();
  const { personaClient } = useClients();
  const canAssign = useCanDo('persona.assign');
  const canRevoke = useCanDo('persona.revoke');
  const readOnly = useIsReadOnly(['persona.assign', 'persona.revoke']);
  const [showAssign, setShowAssign] = useState(false);
  const [mode, setMode] = useState<'assign' | 'revoke'>('assign');
  const [userId, setUserId] = useState('');
  const [personaRoleId, setPersonaRoleId] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [formSuccess, setFormSuccess] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  /**
   * Opens the dialog in assign or revoke mode with cleared messages.
   * @param nextMode Which action the dialog performs.
   */
  function openDialog(nextMode: 'assign' | 'revoke') {
    setMode(nextMode);
    setFormError(null);
    setFormSuccess(null);
    setShowAssign(true);
  }

  /**
   * Submits the dialog.
   * @remarks
   * Steps:
   * 1. Clear messages and mark submitting.
   * 2. Assign or revoke for the typed user and chosen persona, per the mode.
   * 3. On success show a status and refresh; a 409 explains the last-Admin guard, other errors show their message.
   * 4. Always clear the submitting flag.
   */
  async function handleSubmit() {
    setFormError(null);
    setFormSuccess(null);
    setSubmitting(true);
    try {
      if (mode === 'assign') {
        await personaClient.assign(userId.trim(), personaRoleId);
        setFormSuccess('Persona granted.');
      } else {
        await personaClient.revoke(userId.trim(), personaRoleId);
        setFormSuccess('Persona revoked.');
      }
      refresh();
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        setFormError('Cannot revoke: this would leave the tenant with zero Admins.');
      } else {
        setFormError(e instanceof ApiError ? e.message : 'Failed to update persona assignment.');
      }
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        help="personas"
        title="Personas"
        subtitle="Role-based access. Every grant/revoke is re-checked server-side."
        className="mb-0"
        actions={
          canAssign || canRevoke ? (
            <Toolbar label="Persona actions">
              {canAssign && (
                <Button variant="primary" onClick={() => openDialog('assign')}>
                  Assign persona
                </Button>
              )}
              {canRevoke && <Button onClick={() => openDialog('revoke')}>Revoke persona</Button>}
            </Toolbar>
          ) : undefined
        }
      />

      {readOnly && <ReadOnlyNote>You can view personas, but your personas do not allow assigning or revoking them.</ReadOnlyNote>}

      <div className="rounded-md border border-warning bg-warning-tint px-3 py-2 text-xs text-warning" role="note">
        <IconLock size={12} className="mr-1 inline" />
        Mutating actions here are the highest-blast-radius writes in this app. Every grant/revoke is validated against
        the real server-side permission model, not this page's own judgment.
      </div>

      {isLoading && <p className="text-sm text-ink-soft">Loading personas…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}

      {!isLoading && !error && (
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3">
          {personas.map((p) => (
            <div key={p.roleId} className="card">
              <div className="mb-2 flex items-center gap-2">
                <IconPersonas size={16} className="text-accent" />
                <span className="font-display text-sm font-semibold text-ink">{p.name}</span>
              </div>
              <div className="flex flex-wrap gap-1">
                {p.permissionCodes.map((code) => (
                  <span key={code} className="rounded-sm bg-surface-2 px-1.5 py-0.5 font-mono text-[11px] text-ink-soft">
                    {code}
                  </span>
                ))}
              </div>
            </div>
          ))}
        </div>
      )}

      {showAssign && (
        <Dialog title={mode === 'assign' ? 'Assign persona' : 'Revoke persona'} onClose={() => setShowAssign(false)}>
          <div className="flex flex-col gap-3">
            <div>
              <label className="field-label" htmlFor="persona-user-id">
                User ID
              </label>
              <input
                id="persona-user-id"
                className="field-input font-mono"
                placeholder="GUID"
                value={userId}
                onChange={(e) => setUserId(e.target.value)}
                autoFocus
              />
            </div>
            <div>
              <label className="field-label" htmlFor="persona-role-id">
                Persona
              </label>
              <select id="persona-role-id" className="field-input" value={personaRoleId} onChange={(e) => setPersonaRoleId(e.target.value)}>
                <option value="" disabled>
                  Select a persona…
                </option>
                {personas.map((p) => (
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
              <Button onClick={() => setShowAssign(false)}>Close</Button>
              <Button
                variant={mode === 'revoke' ? 'danger' : 'primary'}
                disabled={!userId.trim() || !personaRoleId || submitting}
                onClick={handleSubmit}
              >
                {submitting ? 'Submitting…' : mode === 'assign' ? 'Grant persona' : 'Revoke persona'}
              </Button>
            </div>
          </div>
        </Dialog>
      )}
    </div>
  );
}
