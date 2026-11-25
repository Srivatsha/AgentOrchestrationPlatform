/**
 * File: UsersPage.tsx
 * Added 2026-11-13 (build-admin-users). Configure > Users: the tenant's users with name, email, personas and
 * status, a search box, and per-user Assign and Revoke persona actions (choose by name, never a pasted id).
 * Admin only: the route needs `personas.manage` and the user list route is Admin-only on the server, so a
 * caller who reaches it without permission sees the server's 403 as an error state, never an empty list.
 * Email appears only here and on no other page.
 */
import { useEffect, useState } from 'react';
import { Pager } from '@/shared/ui/Pager';
import { usePagedAdminUsers } from './hooks/usePagedAdminUsers';
import { usePersonas } from '@/shared/hooks/usePersonas';
import { Button, EmptyState, PageHeader } from '@/shared/ui';
import { PersonaGrantDialog } from './PersonaGrantDialog';
import { IconUsers } from '@/shared/ui/icons';
import { useCanDo } from '@/features/auth/permissionMatrix';

/** The row action being performed: which user and whether it grants or revokes. */
interface PendingAction {
  userId: string;
  mode: 'assign' | 'revoke';
}

/**
 * The Users page.
 * @remarks
 * Steps:
 * 1. Keep the typed search and apply it (after a short pause) as the query sent to the server (a new search returns to page 1).
 * 2. Load ONE server page of users (page and page size from the URL) and the personas; show loading, the server's error, an empty state or the table with the Pager.
 * 3. Per row, offer Assign and Revoke when the matrix allows them; both open the shared dialog for that row's user.
 * 4. After an accepted change the list reloads; the dialog reads the refreshed user so its choices stay current.
 */
export function UsersPage() {
  const [searchText, setSearchText] = useState('');
  const [search, setSearch] = useState('');
  const { users, paging, isLoading, error, refresh } = usePagedAdminUsers(search);
  const { personas } = usePersonas();
  const canAssign = useCanDo('persona.assign');
  const canRevoke = useCanDo('persona.revoke');
  const [pending, setPending] = useState<PendingAction | null>(null);

  // Apply the typed text as the server query after a short pause, so each keystroke is not a request.
  useEffect(() => {
    const t = setTimeout(() => setSearch(searchText.trim()), 250);
    return () => clearTimeout(t);
  }, [searchText]);

  const pendingUser = pending ? (users.find((u) => u.userId === pending.userId) ?? null) : null;

  return (
    <div className="flex flex-col gap-4">
      <PageHeader help="users" title="Users" subtitle="People in this tenant and the personas they hold. Admins only." className="mb-0" />

      <div className="filter-card">
        <div>
          <label className="field-label" htmlFor="users-search">
            Search users
          </label>
          <input
            id="users-search"
            type="search"
            className="field-input w-72 max-w-full"
            placeholder="Name or email"
            value={searchText}
            onChange={(e) => setSearchText(e.target.value)}
          />
        </div>
      </div>

      {isLoading && <p className="text-sm text-ink-soft">Loading users…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.status === 403 ? 'You are not allowed to view users. Only Admins can.' : error.message}
        </p>
      )}

      {!isLoading && !error && users.length === 0 && (
        <EmptyState
          icon={<IconUsers size={28} />}
          title={search ? 'No users match your search' : 'No users yet'}
          description={search ? 'Try a different name or email.' : 'Users appear here after they sign in to this tenant.'}
        />
      )}

      {!error && users.length > 0 && (
        <div className="table-card">
          <table className="data-table">
            <caption className="sr-only">Tenant users</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Email</th>
                <th scope="col">Personas</th>
                <th scope="col">Status</th>
                {(canAssign || canRevoke) && <th scope="col">Actions</th>}
              </tr>
            </thead>
            <tbody>
              {users.map((u) => (
                <tr key={u.userId}>
                  <td className="font-medium text-ink">{u.displayName}</td>
                  <td className="text-ink-soft">{u.email}</td>
                  <td>
                    <div className="flex flex-wrap gap-1">
                      {u.personas.length === 0 && <span className="text-ink-muted">None</span>}
                      {u.personas.map((p) => (
                        <span key={p.personaRoleId} className="rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs text-ink">
                          {p.name}
                        </span>
                      ))}
                    </div>
                  </td>
                  <td className={u.status === 'Active' ? 'text-success' : 'text-warning'}>{u.status === 'NoPersona' ? 'No persona' : u.status}</td>
                  {(canAssign || canRevoke) && (
                    <td>
                      <div className="flex gap-1">
                        {canAssign && (
                          <Button size="sm" aria-label={`Assign persona to ${u.displayName}`} onClick={() => setPending({ userId: u.userId, mode: 'assign' })}>
                            Assign
                          </Button>
                        )}
                        {canRevoke && (
                          <Button
                            size="sm"
                            aria-label={`Revoke persona from ${u.displayName}`}
                            disabled={u.personas.length === 0}
                            onClick={() => setPending({ userId: u.userId, mode: 'revoke' })}
                          >
                            Revoke
                          </Button>
                        )}
                      </div>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
          <Pager paging={paging} label="Users pages" className="border-t border-line px-3" />
        </div>
      )}

      {pending && pendingUser && (
        <PersonaGrantDialog mode={pending.mode} personas={personas} fixedUser={pendingUser} onClose={() => setPending(null)} onChanged={refresh} />
      )}
    </div>
  );
}
