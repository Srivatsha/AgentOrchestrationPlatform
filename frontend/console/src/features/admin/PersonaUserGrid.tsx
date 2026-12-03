/**
 * File: PersonaUserGrid.tsx
 * The Access page's People grid (build-access-page: email and a Status column show only when the page passes `showEmail` and
 * `showStatus`, i.e. to holders of `personas.manage`): one row per user (about 40px high), one column per role, a checked box where the
 * user holds the role. For a caller who may manage roles every box is a real checkbox button that assigns or revokes (the
 * page decides what happens on click); without that permission the same grid is read-only (the check is plain text with an
 * accessible name). Fixed layout: the user column takes about 30% and the personas share the rest, so there is no sideways scroll at
 * normal widths. The user cell is a plain white cell (name in regular case, email small and muted beneath), not a header cell.
 * Presentational: no client calls, tokens only.
 * Reworked 2026-11-25 (owner feedback): compact rows, standard checkboxes, white user column. The checkbox look (20px box, control-border
 * edge, accent fill when checked) is the shared [role=checkbox] rule in src/index.css.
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
  /** Show each person's email under their name (callers holding `personas.manage` only). Defaults to false. */
  readonly showEmail?: boolean;
  /** Show a Status column (callers holding `personas.manage` only). Defaults to false. */
  readonly showStatus?: boolean;
}

/** The words on screen for a user status (the API's `NoPersona` reads "No role"). */
export const statusLabel = (status: string): string => (status === 'NoPersona' ? 'No role' : status);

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
export function PersonaUserGrid({ users, personas, canManage, busyKey, onToggle, showEmail = false, showStatus = false }: PersonaUserGridProps) {
  return (
    <div className="table-card overflow-x-auto">
      <table className="data-table table-fixed" data-testid="persona-user-grid">
        <caption className="sr-only">Which users hold which roles</caption>
        <colgroup>
          <col className="w-[30%]" />
          {personas.map((p) => (
            <col key={p.roleId} />
          ))}
          {showStatus && <col className="w-[10%]" />}
        </colgroup>
        <thead>
          <tr>
            <th scope="col">User</th>
            {personas.map((p) => (
              <th key={p.roleId} scope="col" className="truncate px-1 text-center">
                {p.name}
              </th>
            ))}
            {showStatus && <th scope="col">Status</th>}
          </tr>
        </thead>
        <tbody>
          {users.map((u) => (
            <tr key={u.userId} data-testid={`persona-user-row-${u.userId}`} className="h-10">
              <td data-testid="persona-user-cell" className="truncate bg-surface py-1 text-left text-ink">
                <span className="font-medium">{u.displayName}</span>
                {showEmail && <span className="block truncate text-xs text-ink-muted">{u.email}</span>}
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
                        className="inline-flex items-center justify-center align-middle"
                      >
                        {held && <IconCheck size={14} strokeWidth={3} aria-hidden="true" />}
                      </button>
                    ) : (
                      <span role="img" aria-label={name} data-held={held} className={held ? 'text-accent' : 'text-ink-muted'}>
                        {held ? <IconCheck size={14} aria-hidden="true" /> : <span aria-hidden="true">–</span>}
                      </span>
                    )}
                  </td>
                );
              })}
              {showStatus && (
                <td data-testid="persona-user-status" className={`truncate py-1 text-sm ${u.status === 'Active' ? 'text-success' : 'text-warning'}`}>
                  {statusLabel(u.status)}
                </td>
              )}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
