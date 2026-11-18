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
 * Updated 2026-11-13 (build-admin-users): each card lists who holds the persona (Admins only, names without email), and Assign/Revoke choose the user by name through the shared PersonaGrantDialog instead of a pasted GUID; the LastAdmin 409 and a 403 show as error states.
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/personas`).
 */
import { useState } from 'react';
import { usePersonas } from '../hooks/usePersonas';
import { usePersonaHolders } from '../hooks/usePersonaHolders';
import { Button, PageHeader, Pager, ReadOnlyNote, Toolbar, usePaging } from '../components/ui';
import { PersonaGrantDialog } from '../components/admin/PersonaGrantDialog';
import { IconLock, IconPersonas } from '../components/icons';
import { useCanDo, useIsReadOnly } from '../auth/permissionMatrix';

/**
 * The Personas page: every persona, what it grants and who holds it, plus Assign and Revoke for those allowed.
 * @remarks
 * Steps:
 * 1. Load the personas and read the two action permissions from the matrix.
 * 2. Load the holders only for a caller who may manage personas (the holders route is Admin-only); a failure shows a note, never an empty list.
 * 3. Show the toolbar buttons the user is allowed; with none allowed, show a read-only note.
 * 4. The shared dialog (assign or revoke) picks the user by name and submits; the server re-checks and its refusals show as errors.
 */
export function PersonasPage() {
  const { personas, isLoading, error } = usePersonas();
  const canAssign = useCanDo('persona.assign');
  const canRevoke = useCanDo('persona.revoke');
  const readOnly = useIsReadOnly(['persona.assign', 'persona.revoke']);
  const canSeeHolders = useCanDo('users.view');
  const { holders, error: holdersError, refresh: refreshHolders } = usePersonaHolders(canSeeHolders);
  const [mode, setMode] = useState<'assign' | 'revoke' | null>(null);
  // The persona cards (each with its holders) are a small, fully loaded list: paged client-side with the shared Pager.
  const paging = usePaging(personas.length);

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
                <Button variant="primary" onClick={() => setMode('assign')}>
                  Assign persona
                </Button>
              )}
              {canRevoke && <Button onClick={() => setMode('revoke')}>Revoke persona</Button>}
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
      {holdersError && (
        <p className="text-sm text-danger" role="alert">
          Could not load who holds each persona: {holdersError.message}
        </p>
      )}

      {!isLoading && !error && (
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3">
          {paging.slice(personas).map((p) => {
            const held = holders.find((h) => h.personaRoleId === p.roleId)?.holders ?? [];
            return (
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
                {canSeeHolders && !holdersError && (
                  <div className="mt-3 border-t border-line pt-2" aria-label={`Holders of ${p.name}`}>
                    <p className="text-xs font-medium text-ink-soft">Held by ({held.length})</p>
                    <p className="text-sm text-ink">{held.length === 0 ? 'Nobody' : held.map((h) => h.displayName).join(', ')}</p>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
      {!isLoading && !error && <Pager paging={paging} label="Personas pages" />}

      {mode && <PersonaGrantDialog mode={mode} personas={personas} onClose={() => setMode(null)} onChanged={refreshHolders} />}
    </div>
  );
}
