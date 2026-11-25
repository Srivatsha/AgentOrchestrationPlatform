/**
 * File: navVisibility.ts
 * Decides which left-nav links the signed-in user is shown, from permission codes. This is UX only: it
 * hides a link the user could not use anyway (an item with a `permission` is shown only when that code
 * is held), and the server's authorization remains the real authority on every call. A group left with
 * no visible link is dropped so no empty section header is shown.
 */
import type { NavGroupDef } from './navConfig';

/**
 * Filters the nav definition for one set of permission codes.
 * @param groups The full nav definition (`NAV_GROUPS`).
 * @param codes The permission codes held, or undefined while loading / after a failed lookup.
 * @returns Groups containing only the items the codes allow; items without a `permission` are
 * visible to everyone, and groups that end up empty are removed.
 * @remarks
 * Steps:
 * 1. Keep an item when it has no `permission`/`anyPermission`, or the codes contain it (any one of `anyPermission`; no codes means gated items hide).
 * 2. Keep a group only when at least one item remains.
 */
export function visibleNavGroups(groups: readonly NavGroupDef[], codes: readonly string[] | undefined): NavGroupDef[] {
  return groups
    .map((group) => ({
      ...group,
      items: group.items.filter((item) => {
        const needed = item.anyPermission ?? (item.permission ? [item.permission] : []);
        return needed.length === 0 || (codes !== undefined && needed.some((c) => codes.includes(c)));
      }),
    }))
    .filter((group) => group.items.length > 0);
}
