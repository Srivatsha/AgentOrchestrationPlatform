/**
 * File: useApprovalRule.ts
 * Added 2026-12-02 (build-simple-approvals). Reads the tenant's "Require a second person" rule once for a page, so wording and notes
 * can say whether a maker may approve their own item. It decides only what to SAY; the server decides what is allowed. While the rule
 * is loading, or when it cannot be read, the answer is `null` and pages keep the safe wording (a second person is needed).
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';

/** The sentence shown on an item that its maker approved or published in a tenant that does not require a second person. */
export const SELF_APPROVED_TEXT = 'Approved by you (a second person is not required in this tenant)';

/**
 * Says whether the tenant requires a second person.
 * @returns True or false once read; null while loading or when the read failed (treat as required).
 * @remarks Steps: ask the settings client once on mount; ignore the answer after unmount; a failure leaves null (no guess, no retry loop).
 */
export function useRequireSecondPerson(): boolean | null {
  const { approvalSettingsClient } = useClients();
  const [value, setValue] = useState<boolean | null>(null);
  useEffect(() => {
    let cancelled = false;
    approvalSettingsClient
      .get()
      .then((s) => {
        if (!cancelled) setValue(s.requireSecondPerson);
      })
      .catch(() => {
        if (!cancelled) setValue(null);
      });
    return () => {
      cancelled = true;
    };
  }, [approvalSettingsClient]);
  return value;
}

/**
 * Whether an item was approved or published by the person who made it.
 * @param maker The user id of the maker (version author, or submitter), or null.
 * @param approver The user id of who approved or published it, or null while undecided.
 * @returns True when both are known and equal.
 */
export function isSelfApproved(maker: string | null | undefined, approver: string | null | undefined): boolean {
  return !!maker && !!approver && maker === approver;
}
