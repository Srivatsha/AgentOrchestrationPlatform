/**
 * File: IApprovalSettingsClient.ts
 * Added 2026-12-02 (build-simple-approvals). The Console's contract for the tenant's approval rule "Require a second person":
 * when on (the default) the person who made an item cannot approve or publish it; when off, the maker may approve their own item
 * and the server audits it as self-approved. Reading needs `agents.view`; only a tenant Admin may change it (`canChange` says so
 * for the caller; the server stays the authority). Shapes mirror the Platform API's camelCase JSON under `/api/v1/tenant/approval-settings`.
 */

/** The tenant's approval rule, as read for the calling user. */
export interface ApprovalSettings {
  /** True (the default) when a second person must approve; false when the maker may approve their own item. */
  requireSecondPerson: boolean;
  /** True when the caller may change it (tenant Admin). */
  canChange: boolean;
  /** When it was last changed (UTC), or null when it never was. */
  updatedAt: string | null;
  /** Who last changed it, or null. */
  updatedByUserId: string | null;
}

/** Reads and changes the tenant's approval rule. Implementations throw `ApiError` on a non-2xx response. */
export interface IApprovalSettingsClient {
  /** Reads the rule (`GET /api/v1/tenant/approval-settings`, permission agents.view). */
  get(): Promise<ApprovalSettings>;
  /** Changes the rule (`PUT`, tenant Admin only) and returns the new state. */
  put(requireSecondPerson: boolean): Promise<ApprovalSettings>;
}
