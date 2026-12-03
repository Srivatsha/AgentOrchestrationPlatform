/**
 * File: PersonasPage.tsx
 * The Personas module -- the highest-blast-radius module in this app (component-technical-specification.md §1's addendum).
 * Two tabs on the header band, held in the URL (`?tab=`):
 *  - "Users and personas" (default): a grid with users as rows and personas as columns; a check marks a held persona and, for a
 *    caller who may manage personas, clicking a cell assigns it or (after a confirmation) revokes it. Searching narrows the users.
 *  - "Personas and permissions": a read-only grid with permissions as rows (grouped by area, collapsible, with a Level column,
 *    Level filter and search) and personas as columns.
 * Every change is re-validated server-side (IPersonaAssignmentService): a 403 and the last-Admin 409 show as plain messages above the
 * grid and the cell keeps its old state, never a silent no-op or a false success.
 *
 * Rewritten 2026-11-25 (polish final, owner: "2 tabs, Users to Role Mapping, Role to Permissions mapping as grid"): replaces the persona
 * cards and the Assign/Revoke dialog buttons. The shared PersonaGrantDialog stays for the Users page.
 * Updated 2026-12-02 (build-simple-approvals): a third tab "Approval rule" holds the tenant's "Require a second person" switch (`ApprovalRulePanel`).
 * Earlier history: 2026-11-08 design system and permission gating; 2026-11-13 holders and user pickers; 2026-11-08 "?" help link (`/help/personas`).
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

/** The two tabs. */
type PersonasTab = 'users' | 'permissions' | 'approvals';

/**
 * The Personas page.
 * @returns The page element with its two tabs and their loading, error and empty states.
 * @remarks
 * Steps:
 * 1. Read the tab from `?tab=` (anything but `permissions` is the users tab); load the personas, and the users when the caller may view them.
 * 2. Users tab: filter users by the search text, page them with the shared Pager, and draw the grid.
 * 3. A cell click on an unheld persona calls `assign` at once; on a held one it opens a confirmation, then calls `revoke`.
 * 4. On success reload the users; on failure show `describePersonaError` and change nothing.
 * 5. Permissions tab: draw the read-only grid (it carries its own filters and explanatory lines).
 */
export function PersonasPage() {
  const { personaClient } = useClients();
  const [params, setParams] = useSearchParams();
  const rawTab = params.get('tab');
  const tab: PersonasTab = rawTab === 'permissions' ? 'permissions' : rawTab === 'approvals' ? 'approvals' : 'users';
  const { personas, isLoading, error } = usePersonas();
  const canAssign = useCanDo('persona.assign');
  const canRevoke = useCanDo('persona.revoke');
  const canManage = canAssign && canRevoke;
  const canViewUsers = useCanDo('users.view');
  const { users, isLoading: usersLoading, error: usersError, refresh } = useAdminUsers('', canViewUsers && tab === 'users');
  const [search, setSearch] = useState('');
  const [busyKey, setBusyKey] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [confirm, setConfirm] = useState<{ user: AdminUser; persona: Persona } | null>(null);

  const q = search.trim().toLowerCase();
  const filtered = users.filter((u) => !q || u.displayName.toLowerCase().includes(q) || u.email.toLowerCase().includes(q));
  const paging = usePaging(filtered.length, { resetKey: q });

  /** Switches tab by rewriting `?tab=`, dropping the other tab's paging parameters. */
  function selectTab(next: PersonasTab): void {
    setActionError(null);
    setParams(next === 'users' ? {} : { tab: next }, { replace: true });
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
        help="personas"
        title="Personas"
        subtitle="Who holds which persona, and what each persona allows. Every change is re-checked by the server."
        className="mb-0"
        tabs={
          <Tabs
            label="Personas sections"
            value={tab}
            onChange={(id) => selectTab(id as PersonasTab)}
            tabs={[
              { id: 'users', label: 'Users and personas' },
              { id: 'permissions', label: 'Personas and permissions' },
              { id: 'approvals', label: 'Approval rule' },
            ]}
          />
        }
      />

      {isLoading && <p className="text-sm text-ink-soft">Loading personas…</p>}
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

      {!isLoading && !error && tab === 'users' && (
        <>
          {!canManage && <ReadOnlyNote>You can view personas, but your personas do not allow assigning or revoking them.</ReadOnlyNote>}
          {!canViewUsers && <p className="text-sm text-ink-soft">You do not have permission to view users.</p>}
          {usersError && (
            <p className="text-sm text-danger" role="alert">
              Could not load users: {usersError.message}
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
                  <input id="persona-user-search" type="search" className="field-input pl-7" placeholder="Name or email" value={search} onChange={(e) => setSearch(e.target.value)} />
                </div>
              </div>
              {usersLoading && users.length === 0 && <p className="text-sm text-ink-soft">Loading users…</p>}
              {!usersLoading && filtered.length === 0 && (
                <p className="rounded-md border border-line bg-surface p-4 text-sm text-ink-soft" role="status">
                  {users.length === 0 ? 'No users yet.' : 'No users match this search.'}
                </p>
              )}
              {filtered.length > 0 && (
                <div>
                  <PersonaUserGrid users={paging.slice(filtered)} personas={personas} canManage={canManage} busyKey={busyKey} onToggle={handleToggle} />
                  <Pager paging={paging} label="Users pages" />
                </div>
              )}
            </>
          )}
        </>
      )}

      {!isLoading && !error && tab === 'permissions' && (
        <PersonaPermissionGrid personas={personas} />
      )}

      {tab === 'approvals' && <ApprovalRulePanel />}

      {confirm && (
        <ConfirmDialog
          title="Revoke persona"
          tone="danger"
          confirmLabel="Revoke persona"
          busy={busyKey !== null}
          onConfirm={() => void change(confirm.user, confirm.persona, 'revoke')}
          onCancel={() => setConfirm(null)}
        >
          Revoke <strong>{confirm.persona.name}</strong> from <strong>{confirm.user.displayName}</strong>? They lose what that persona allows straight away.
        </ConfirmDialog>
      )}
    </div>
  );
}
