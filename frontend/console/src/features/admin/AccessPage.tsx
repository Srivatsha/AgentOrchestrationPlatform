/**
 * File: AccessPage.tsx
 * Configure > Access (build-access-page, owner go-ahead 2026-12-02). One page for who may do what, replacing the separate Users and
 * Personas pages. Three tabs on the header band, held in the URL (`?tab=people|roles|approvals`):
 *  - "People" (default): a grid with users as rows and roles as columns; a check marks a held role and, for a caller who may manage
 *    roles, clicking a cell assigns it or (after a confirmation) revokes it. Searching narrows the users. Callers holding
 *    `personas.manage` (Admins) also see each person's email and status; nobody else does.
 *  - "Roles and permissions": a read-only grid with permissions as rows (grouped by area, collapsible, with a Level column,
 *    Level filter and search) and roles as columns.
 *  - "Approval rule": the tenant's "Require a second person" switch (`ApprovalRulePanel`).
 * Every change is re-validated server-side (IPersonaAssignmentService): a 403 and the last-Admin 409 show as plain messages above the
 * grid and the cell keeps its old state, never a silent no-op or a false success.
 * Display only: the code keeps its "persona" identifiers (routes, API fields, permission codes, test ids); only the words on screen
 * say "role". The old `/users` and `/personas` links redirect here (see router.tsx).
 * History: 2026-11-25 rewrite as a grid (owner polish); 2026-12-02 third tab (build-simple-approvals); 2026-12-02 renamed from
 * PersonasPage and merged with the Users page (build-access-page).
 */
import { useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { usePersonas } from '@/shared/hooks/usePersonas';
import { useClients } from '@/shared/api/ClientProvider';
import { PageHeader, Pager, ReadOnlyNote, Tabs, usePaging } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { IconSearch } from '@/shared/ui/icons';
import { useCanDo } from '@/features/auth/permissionMatrix';
import type { AdminUser } from '@/shared/api/IAdminUsersClient';
import type { Persona } from '@/shared/api/IPersonaClient';
import { useAdminUsers } from './hooks/useAdminUsers';
import { describePersonaError } from './PersonaGrantDialog';
import { PersonaUserGrid, cellKey } from './PersonaUserGrid';
import { PersonaPermissionGrid } from './PersonaPermissionGrid';
import { ApprovalRulePanel } from './ApprovalRulePanel';

/** The three tabs, as written in `?tab=`. */
export type AccessTab = 'people' | 'roles' | 'approvals';

/**
 * The Access page.
 * @returns The page element with its three tabs and their loading, error and empty states.
 * @remarks
 * Steps:
 * 1. Read the tab from `?tab=` (anything but `roles` or `approvals` is the People tab); load the roles, and the users when the caller may view them.
 * 2. People tab: filter users by the search text (email only counts for a caller who may see email), page them with the shared Pager, and draw the grid.
 * 3. A cell click on an unheld role calls `assign` at once; on a held one it opens a confirmation, then calls `revoke`.
 * 4. On success reload the users; on failure show `describePersonaError` and change nothing.
 * 5. Roles tab: draw the read-only grid (it carries its own filters and explanatory lines). Approval tab: the rule panel.
 */
export function AccessPage() {
  const { personaClient } = useClients();
  const [params, setParams] = useSearchParams();
  const rawTab = params.get('tab');
  const tab: AccessTab = rawTab === 'roles' ? 'roles' : rawTab === 'approvals' ? 'approvals' : 'people';
  const { personas, isLoading, error } = usePersonas();
  const canAssign = useCanDo('persona.assign');
  const canRevoke = useCanDo('persona.revoke');
  const canManage = canAssign && canRevoke;
  const canViewUsers = useCanDo('users.view');
  // Email and status are for Admins (`personas.manage`) only; the matrix maps `persona.assign` to that code.
  const showPrivate = canAssign;
  const { users, isLoading: usersLoading, error: usersError, refresh } = useAdminUsers('', canViewUsers && tab === 'people');
  const [search, setSearch] = useState('');
  const [busyKey, setBusyKey] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [confirm, setConfirm] = useState<{ user: AdminUser; persona: Persona } | null>(null);

  const q = search.trim().toLowerCase();
  const filtered = users.filter((u) => !q || u.displayName.toLowerCase().includes(q) || (showPrivate && u.email.toLowerCase().includes(q)));
  const paging = usePaging(filtered.length, { resetKey: q });

  /** Switches tab by rewriting `?tab=`, dropping the other tab's paging parameters. */
  function selectTab(next: AccessTab): void {
    setActionError(null);
    setParams({ tab: next }, { replace: true });
  }

  /** Runs one assign or revoke for a cell and reports the outcome. */
  async function change(user: AdminUser, persona: Persona, mode: 'assign' | 'revoke'): Promise<void> {
    setActionError(null);
    setBusyKey(cellKey(user.userId, persona.roleId));
    try {
      if (mode === 'assign') await personaClient.assign(user.userId, persona.roleId);
      else await personaClient.revoke(user.userId, persona.roleId);
      refresh();
    } catch (e) {
      setActionError(describePersonaError(e, mode));
    } finally {
      setBusyKey(null);
      setConfirm(null);
    }
  }

  /** A cell was clicked: assign straight away, but ask before revoking. */
  function handleToggle(user: AdminUser, persona: Persona): void {
    if (user.personas.some((h) => h.personaRoleId === persona.roleId)) setConfirm({ user, persona });
    else void change(user, persona, 'assign');
  }

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        help="access"
        title="Access"
        subtitle="Who holds which role, what each role allows, and whether a second person must approve. Every change is re-checked by the server."
        className="mb-0"
        tabs={
          <Tabs
            label="Access sections"
            value={tab}
            onChange={(id) => selectTab(id as AccessTab)}
            tabs={[
              { id: 'people', label: 'People' },
              { id: 'roles', label: 'Roles and permissions' },
              { id: 'approvals', label: 'Approval rule' },
            ]}
          />
        }
      />

      {isLoading && <p className="text-sm text-ink-soft">Loading roles…</p>}
      {error && (
        <p className="text-sm text-danger" role="alert">
          {error.message}
        </p>
      )}
      {actionError && (
        <p className="text-sm text-danger" role="alert">
          {actionError}
        </p>
      )}

      {!isLoading && !error && tab === 'people' && (
        <>
          {!canManage && <ReadOnlyNote>You can view roles, but your roles do not allow assigning or revoking them.</ReadOnlyNote>}
          {!canViewUsers && <p className="text-sm text-ink-soft">You do not have permission to view people.</p>}
          {usersError && (
            <p className="text-sm text-danger" role="alert">
              {usersError.status === 403 ? 'You are not allowed to view people. Only Admins can.' : `Could not load people: ${usersError.message}`}
            </p>
          )}
          {canViewUsers && !usersError && (
            <>
              <div className="max-w-sm">
                <label className="field-label" htmlFor="persona-user-search">
                  Search users
                </label>
                <div className="relative">
                  <IconSearch size={14} aria-hidden="true" className="pointer-events-none absolute left-2 top-1/2 -translate-y-1/2 text-ink-muted" />
                  <input
                    id="persona-user-search"
                    type="search"
                    className="field-input pl-7"
                    placeholder={showPrivate ? 'Name or email' : 'Name'}
                    value={search}
                    onChange={(e) => setSearch(e.target.value)}
                  />
                </div>
              </div>
              {usersLoading && users.length === 0 && <p className="text-sm text-ink-soft">Loading people…</p>}
              {!usersLoading && filtered.length === 0 && (
                <p className="rounded-md border border-line bg-surface p-4 text-sm text-ink-soft" role="status">
                  {users.length === 0 ? 'No users yet. People appear here after they sign in to this tenant.' : 'No users match this search.'}
                </p>
              )}
              {filtered.length > 0 && (
                <div>
                  <PersonaUserGrid
                    users={paging.slice(filtered)}
                    personas={personas}
                    canManage={canManage}
                    busyKey={busyKey}
                    onToggle={handleToggle}
                    showEmail={showPrivate}
                    showStatus={showPrivate}
                  />
                  <Pager paging={paging} label="Users pages" />
                </div>
              )}
            </>
          )}
        </>
      )}

      {!isLoading && !error && tab === 'roles' && <PersonaPermissionGrid personas={personas} />}

      {tab === 'approvals' && <ApprovalRulePanel />}

      {confirm && (
        <ConfirmDialog
          title="Revoke role"
          tone="danger"
          confirmLabel="Revoke role"
          busy={busyKey !== null}
          onConfirm={() => void change(confirm.user, confirm.persona, 'revoke')}
          onCancel={() => setConfirm(null)}
        >
          Revoke <strong>{confirm.persona.name}</strong> from <strong>{confirm.user.displayName}</strong>? They lose what that role allows straight away.
        </ConfirmDialog>
      )}
    </div>
  );
}
