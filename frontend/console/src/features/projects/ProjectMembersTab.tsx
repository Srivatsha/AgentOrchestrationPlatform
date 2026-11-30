/**
 * File: ProjectMembersTab.tsx
 * Added 2026-11-13 (build-admin-users). The project's Members tab: who belongs to the project and with which
 * persona, plus Add (pick a tenant user by name and a member persona) and Remove. Membership decides who can
 * see the project at all, so the controls show only when the matrix allows `project.members.manage`; the
 * server decides for real (projects.manage AND Admin or owner of this project), and its 403, 400 and 404
 * answers show as error alerts, never as a success. Names come from the name-only tenant directory, so no
 * email appears here and no other tenant's users can be picked.
 */
import { useEffect, useMemo, useState } from 'react';
import { Pager } from '@/shared/ui/Pager';
import { usePagedQuery } from '@/shared/hooks/usePagedQuery';
import { useClients } from '@/shared/api/ClientProvider';
import { usePersonas } from '@/shared/hooks/usePersonas';
import { Button, EmptyState } from '@/shared/ui';
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog';
import { IconUsers } from '@/shared/ui/icons';
import { ApiError } from '@/shared/api/errors';
import { useCanDo } from '@/features/auth/permissionMatrix';
import type { DirectoryMember } from '@/shared/api/IAdminUsersClient';
import type { ProjectMember } from '@/shared/api/IProjectClient';

/** The personas a project member may hold; the server refuses Admin here, so the Console does not offer it. */
export const MEMBER_PERSONA_NAMES: readonly string[] = ['Project Owner', 'Author', 'Approver', 'Viewer', 'Operator'];

/**
 * Turns a failed member change into a message a person can act on.
 * @param e The thrown value.
 * @param verb What was attempted, e.g. "add the member".
 * @returns The text for the error alert.
 * @remarks
 * Steps:
 * 1. A 409 with code `last_project_owner` says the project must keep at least one Project Owner and to assign another first.
 * 2. A 403 says only an Admin or an owner of this project can change its members.
 * 3. Any other ApiError (400 not in tenant or persona not allowed, 404) shows the server's message.
 * 4. Anything else a generic line.
 */
export function describeMemberError(e: unknown, verb: string): string {
  if (e instanceof ApiError && e.status === 409 && e.code === 'last_project_owner') {
    return `Could not ${verb}: a project must keep at least one Project Owner. Make someone else a Project Owner first, then try again.`;
  }
  if (e instanceof ApiError && e.status === 403) {
    return `Could not ${verb}: only an Admin or an owner of this project can change its members.`;
  }
  return `Could not ${verb}: ${e instanceof ApiError ? e.message : 'the request failed.'}`;
}

/**
 * The Members tab for one project.
 * @param projectId The project whose members are shown.
 * @remarks
 * Steps:
 * 1. Load ONE server page of members (page and page size from the URL), the name-only directory and the personas.
 * 2. Show a table of name and persona; the name comes from the members API (resolved server-side), then the directory,
 *    and only a user neither knows shows as "Unknown user".
 * 3. With the permission, show Add (users not already members, member personas only) and a Remove per row.
 * 4. Every write waits for the server; on success the list reloads, on failure an alert shows and nothing changes.
 */
export function ProjectMembersTab({ projectId }: { projectId: string }) {
  const { projectClient, adminUsersClient } = useClients();
  const { personas } = usePersonas();
  const canManage = useCanDo('project.members.manage');
  const [directory, setDirectory] = useState<DirectoryMember[]>([]);
  const [directoryLoading, setDirectoryLoading] = useState(true);
  const [directoryError, setDirectoryError] = useState<string | null>(null);
  const {
    items: members,
    paging,
    isLoading: membersLoading,
    error: membersError,
    refresh,
  } = usePagedQuery<ProjectMember>((page, pageSize) => projectClient.listMembersPage(projectId, page, pageSize), [projectClient, projectId], {
    resetKey: projectId,
    failureMessage: 'Failed to load members.',
  });
  const isLoading = membersLoading || directoryLoading;
  const loadError = membersError ? membersError.message : null;
  const [actionError, setActionError] = useState<string | null>(null);
  const [newUserId, setNewUserId] = useState('');
  const [newPersonaId, setNewPersonaId] = useState('');
  const [busy, setBusy] = useState(false);
  const [removing, setRemoving] = useState<ProjectMember | null>(null);

  // The name-only directory is small and not a grid: load it once per project (and again after a member change, via refresh below).
  useEffect(() => {
    let cancelled = false;
    setDirectoryLoading(true);
    setDirectoryError(null);
    adminUsersClient
      .listDirectory()
      .then((d) => {
        if (!cancelled) setDirectory(d);
      })
      .catch((e: unknown) => {
        if (cancelled) return;
        setDirectory([]);
        setDirectoryError(`Could not load the user directory: ${e instanceof ApiError ? e.message : 'the request failed.'}`);
      })
      .finally(() => {
        if (!cancelled) setDirectoryLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [adminUsersClient, projectId]);

  /** Resolves a member to a display name: the server's name first, then the directory, else "Unknown user". */
  const nameOf = (member: ProjectMember) =>
    member.displayName || directory.find((d) => d.userId === member.userId)?.displayName || 'Unknown user';
  /** Resolves a persona role id to its persona name, or "Unknown persona" when it is not listed. */
  const personaName = (roleId: string) => personas.find((p) => p.roleId === roleId)?.name ?? 'Unknown persona';
  const memberPersonas = useMemo(() => personas.filter((p) => MEMBER_PERSONA_NAMES.includes(p.name)), [personas]);
  // Only this page's members are known, so users already on other pages can still be offered; granting one again just changes the persona (the server upserts).
  const candidates = directory.filter((d) => !members.some((m) => m.userId === d.userId));

  /** Adds the chosen user with the chosen persona; the server's answer decides success. */
  async function handleAdd() {
    setActionError(null);
    setBusy(true);
    try {
      await projectClient.addMember(projectId, newUserId, newPersonaId);
      setNewUserId('');
      setNewPersonaId('');
      refresh();
    } catch (e) {
      setActionError(describeMemberError(e, 'add the member'));
    } finally {
      setBusy(false);
    }
  }

  /** Removes the member the user confirmed; the server's answer decides success. */
  async function handleRemove(member: ProjectMember) {
    setActionError(null);
    setBusy(true);
    try {
      await projectClient.removeMember(projectId, member.userId);
      refresh();
    } catch (e) {
      setActionError(describeMemberError(e, 'remove the member'));
    } finally {
      setBusy(false);
      setRemoving(null);
    }
  }

  return (
    <div className="flex flex-col gap-3">
      {isLoading && <p className="text-sm text-ink-soft">Loading members…</p>}
      {loadError && (
        <p className="text-sm text-danger" role="alert">
          {loadError}
        </p>
      )}
      {directoryError && (
        <p className="text-sm text-danger" role="alert">
          {directoryError} Member names and adding members are unavailable until it loads.
        </p>
      )}
      {actionError && (
        <p className="text-sm text-danger" role="alert">
          {actionError}
        </p>
      )}

      {canManage && !isLoading && !loadError && !directoryError && (
        <form
          className="flex flex-wrap items-end gap-2"
          aria-label="Add a member"
          onSubmit={(e) => {
            e.preventDefault();
            void handleAdd();
          }}
        >
          <div>
            <label className="field-label" htmlFor="member-user">
              User
            </label>
            <select id="member-user" className="field-input" value={newUserId} onChange={(e) => setNewUserId(e.target.value)}>
              <option value="" disabled>
                {candidates.length === 0 ? 'Everyone is already a member' : 'Select a user…'}
              </option>
              {candidates.map((d) => (
                <option key={d.userId} value={d.userId}>
                  {d.displayName}
                </option>
              ))}
            </select>
          </div>
          <div>
            <label className="field-label" htmlFor="member-persona">
              Persona in this project
            </label>
            <select id="member-persona" className="field-input" value={newPersonaId} onChange={(e) => setNewPersonaId(e.target.value)}>
              <option value="" disabled>
                Select a persona…
              </option>
              {memberPersonas.map((p) => (
                <option key={p.roleId} value={p.roleId}>
                  {p.name}
                </option>
              ))}
            </select>
          </div>
          <Button type="submit" variant="primary" disabled={!newUserId || !newPersonaId || busy}>
            {busy ? 'Working…' : 'Add member'}
          </Button>
        </form>
      )}

      {!isLoading && !loadError && members.length === 0 && (
        <EmptyState
          icon={<IconUsers size={28} />}
          title="No members yet"
          description="Only Admins and project owners can see this project until members are added."
        />
      )}

      {!loadError && members.length > 0 && (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Project members</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Persona</th>
                {canManage && <th scope="col">Actions</th>}
              </tr>
            </thead>
            <tbody>
              {members.map((m) => (
                <tr key={m.userId}>
                  <td className="font-medium text-ink">{nameOf(m)}</td>
                  <td className="text-ink-soft">{personaName(m.personaRoleId)}</td>
                  {canManage && (
                    <td>
                      <Button size="sm" variant="danger-text" aria-label={`Remove ${nameOf(m)}`} disabled={busy} onClick={() => setRemoving(m)}>
                        Remove
                      </Button>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
          <Pager paging={paging} label="Project members pages" className="border-t border-line px-3" />
        </div>
      )}

      {removing && (
        <ConfirmDialog title="Remove member" confirmLabel="Remove" tone="danger" busy={busy} onConfirm={() => handleRemove(removing)} onCancel={() => setRemoving(null)}>
          Remove <strong className="text-ink">{nameOf(removing)}</strong> from this project? They can no longer see it. Their account and other
          projects are not affected.
        </ConfirmDialog>
      )}
    </div>
  );
}
