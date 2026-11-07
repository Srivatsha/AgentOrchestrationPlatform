/**
 * File: navVisibility.ts
 * Decides which left-nav links a signed-in role is shown. This is UX only: it hides a link the role
 * could not use anyway (an item with a `roles` list is shown only to those roles), and the server's
 * authorization policies remain the real authority on every call. A group left with no visible link is
 * dropped so no empty section header is shown.
 */
import type { NavGroupDef } from './navConfig';
import type { Session } from '../auth/AuthContext';

/**
 * Filters the nav definition for one role.
 * @param groups The full nav definition (`NAV_GROUPS`).
 * @param role The signed-in user's role, or undefined when there is no session.
 * @returns Groups containing only the items the role may see; items without a `roles` list are
 * visible to everyone, and groups that end up empty are removed.
 * @remarks
 * Steps:
 * 1. Keep an item when it has no `roles` list, or the role is in it.
 * 2. Keep a group only when at least one item remains.
 */
export function visibleNavGroups(groups: readonly NavGroupDef[], role: Session['role'] | undefined): NavGroupDef[] {
  return groups
    .map((group) => ({
      ...group,
      items: group.items.filter((item) => !item.roles || (role !== undefined && item.roles.includes(role))),
    }))
    .filter((group) => group.items.length > 0);
}
