/**
 * File: fakeApprovalSettingsClient.ts
 * Added 2026-12-02 (build-simple-approvals). A hand-written fake of `IApprovalSettingsClient` for tests: it holds the rule in memory,
 * records every put, and can be told to refuse. The default (rule on, caller cannot change it) is what the hub test harness uses.
 */
import { vi, type Mock } from 'vitest';
import type { ApprovalSettings, IApprovalSettingsClient } from '@/shared/api/IApprovalSettingsClient';

/**
 * Builds the fake.
 * @param initial Overrides of the starting state.
 * @returns A client whose `get` and `put` are mocks over one in-memory state.
 */
export function fakeApprovalSettingsClient(initial: Partial<ApprovalSettings> = {}): IApprovalSettingsClient & { get: Mock; put: Mock } {
  let state: ApprovalSettings = { requireSecondPerson: true, canChange: false, updatedAt: null, updatedByUserId: null, ...initial };
  return {
    get: vi.fn().mockImplementation(async () => ({ ...state })),
    put: vi.fn().mockImplementation(async (requireSecondPerson: boolean) => {
      state = { ...state, requireSecondPerson, updatedAt: '2026-12-02T10:00:00Z', updatedByUserId: 'u-admin' };
      return { ...state };
    }),
  };
}
