/**
 * File: HttpApprovalSettingsClient.ts
 * Added 2026-12-02 (build-simple-approvals). The real `IApprovalSettingsClient`, against `/api/v1/tenant/approval-settings`.
 */
import { apiFetch } from './httpClient';
import type { ApprovalSettings, IApprovalSettingsClient } from './IApprovalSettingsClient';

/** The route of the tenant approval rule. */
const PATH = '/api/v1/tenant/approval-settings';

/** HTTP-backed `IApprovalSettingsClient`. */
export class HttpApprovalSettingsClient implements IApprovalSettingsClient {
  /**
   * Reads the rule.
   * @returns The rule, with whether the caller may change it.
   */
  get(): Promise<ApprovalSettings> {
    return apiFetch<ApprovalSettings>(PATH);
  }

  /**
   * Changes the rule.
   * @param requireSecondPerson The new value.
   * @returns The new state.
   */
  put(requireSecondPerson: boolean): Promise<ApprovalSettings> {
    return apiFetch<ApprovalSettings>(PATH, { method: 'PUT', body: { requireSecondPerson } });
  }
}
