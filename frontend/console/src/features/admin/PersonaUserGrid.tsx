/**
 * File: PersonaUserGrid.tsx
 * The Personas page's "Users and personas" grid: one row per user (about 40px high), one column per persona, a checked box where the
 * user holds the persona. For a caller who may manage personas every box is a real checkbox button that assigns or revokes (the
 * page decides what happens on click); without that permission the same grid is read-only (the check is plain text with an
 * accessible name). Fixed layout: the user column takes about 30% and the personas share the rest, so there is no sideways scroll at
 * normal widths. The user cell is a plain white cell (name in regular case, email small and muted beneath), not a header cell.
 * Presentational: no client calls, tokens only.
 * Reworked 2026-11-25 (owner feedback): compact rows, standard checkboxes, white user column.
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
  /** True when cells are checkboxes; false renders a read-only grid. */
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
 * @returns A fixed-layout table with a header row, a 30% user column and compact rows.
 * @remarks
 * Steps:
 * 1. Header: a "User" column (30%) and one centred column per persona.
 * 2. Per user and persona, decide whether the user holds it from `user.personas`.
 * 3. With manage permission, render a checkbox named "<User>: <Persona>, assigned. Click to revoke" (or "not assigned. Click to assign");
 *    otherwise render the state as text only.
 */
export function PersonaUserGrid({ users, personas, canManage, busyKey, onToggle }: PersonaUserGridProps) {
  return (
    <div className="table-card overflow-x-auto">
      <table className="data-table table-fixed" data-testid="persona-user-grid">
        <caption className="sr-only">Which users hold which personas</caption>
        <colgroup>
          <col className="w-[30%]" />
          {personas.map((p) => (
            <col key={p.roleId} />
          ))}
        </colgroup>
        <thead>
          <tr>
            <th scope="col">User</th>
            {personas.map((p) => (
              <th key={p.roleId} scope="col" className="truncate px-1 text-center">
                {p.name}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {users.map((u) => (
            <tr key={u.userId} data-testid={`persona-user-row-${u.userId}`} className="h-10">
              <td data-testid="persona-user-cell" className="truncate bg-surface py-1 text-left text-ink">
                <span className="font-medium">{u.displayName}</span>
                <span className="block truncate text-xs text-ink-muted">{u.email}</span>
              </td>
              {personas.map((p) => {
                const held = u.personas.some((h) => h.personaRoleId === p.roleId);
                const state = held ? 'assigned' : 'not assigned';
                const name = `${u.displayName}: ${p.name}, ${state}`;
                return (
                  <td key={p.roleId} className="py-1 text-center">
                    {canManage ? (
                      <button
                        type="button"
                        role="checkbox"
                        aria-checked={held}
                        aria-label={`${name}. Click to ${held ? 'revoke' : 'assign'}`}
                        data-testid={`cell-${u.userId}-${p.roleId}`}
                        data-held={held}
                        disabled={busyKey === cellKey(u.userId, p.roleId)}
                        onClick={() => onToggle(u, p)}
                        className={`inline-flex h-4 w-4 items-center justify-center rounded-sm border focus-visible:outline focus-visible:outline-2 focus-visible:outline-accent disabled:opacity-50 ${
                          held ? 'border-accent bg-accent text-accent-ink' : 'border-line bg-surface hover:border-accent'
                        }`}
                      >
                        {held && <IconCheck size={12} aria-hidden="true" />}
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
