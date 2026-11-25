/**
 * File: PersonaUserGrid.tsx
 * The Personas page's "Users and personas" grid: one row per user, one column per persona, a check where the user holds the
 * persona. For a caller who may manage personas every cell is a real button that assigns or revokes (the page decides what
 * happens on click); without that permission the same grid is read-only (the check is plain text with an accessible name). The
 * first column stays in view while a wide grid scrolls sideways. Presentational: no client calls, tokens only.
 */
import type { AdminUser } from '@/shared/api/IAdminUsersClient';
import type { Persona } from '@/shared/api/IPersonaClient';
import { IconCheck } from '@/shared/ui/icons';

/** Props of {@link PersonaUserGrid}. */
export interface PersonaUserGridProps {
  /** The users to show as rows (already filtered and paged by the page). */
  readonly users: readonly AdminUser[];
  /** The personas to show as columns. */
  readonly personas: readonly Persona[];
  /** True when cells are buttons; false renders a read-only grid. */
  readonly canManage: boolean;
  /** The cell being changed (`userId|roleId`), disabled while its request runs. */
  readonly busyKey: string | null;
  /** Called with the user and persona of the clicked cell. */
  readonly onToggle: (user: AdminUser, persona: Persona) => void;
}

/** The key that names one cell. */
export const cellKey = (userId: string, roleId: string): string => `${userId}|${roleId}`;

/**
 * Renders the users-by-personas grid.
 * @param props See {@link PersonaUserGridProps}.
 * @returns A scrollable table with a sticky first column.
 * @remarks
 * Steps:
 * 1. Header: a "User" column and one column per persona.
 * 2. Per user and persona, decide whether the user holds it from `user.personas`.
 * 3. With manage permission, render a button named "<User>: <Persona>, assigned. Click to revoke" (or "not assigned. Click to assign");
 *    otherwise render the state as text only.
 */
export function PersonaUserGrid({ users, personas, canManage, busyKey, onToggle }: PersonaUserGridProps) {
  return (
    <div className="table-card overflow-x-auto">
      <table className="data-table" data-testid="persona-user-grid">
        <caption className="sr-only">Which users hold which personas</caption>
        <thead>
          <tr>
            <th scope="col" className="sticky left-0 z-10 bg-surface-2">
              User
            </th>
            {personas.map((p) => (
              <th key={p.roleId} scope="col" className="text-center">
                {p.name}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {users.map((u) => (
            <tr key={u.userId} data-testid={`persona-user-row-${u.userId}`}>
              <th scope="row" className="sticky left-0 z-10 whitespace-nowrap bg-surface text-left font-medium text-ink">
                {u.displayName}
                <span className="block text-xs font-normal text-ink-soft">{u.email}</span>
              </th>
              {personas.map((p) => {
                const held = u.personas.some((h) => h.personaRoleId === p.roleId);
                const state = held ? 'assigned' : 'not assigned';
                const name = `${u.displayName}: ${p.name}, ${state}`;
                return (
                  <td key={p.roleId} className="text-center">
                    {canManage ? (
                      <button
                        type="button"
                        aria-label={`${name}. Click to ${held ? 'revoke' : 'assign'}`}
                        data-testid={`cell-${u.userId}-${p.roleId}`}
                        data-held={held}
                        disabled={busyKey === cellKey(u.userId, p.roleId)}
                        onClick={() => onToggle(u, p)}
                        className={`inline-flex h-8 w-8 items-center justify-center rounded-md border focus-visible:outline focus-visible:outline-2 focus-visible:outline-accent ${
                          held ? 'border-accent bg-accent-tint text-accent' : 'border-line text-transparent hover:border-accent'
                        }`}
                      >
                        <IconCheck size={14} aria-hidden="true" />
                      </button>
                    ) : (
                      <span role="img" aria-label={name} data-held={held} className={held ? 'text-accent' : 'text-ink-muted'}>
                        {held ? <IconCheck size={14} aria-hidden="true" /> : <span aria-hidden="true">–</span>}
                      </span>
                    )}
                  </td>
                );
              })}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
