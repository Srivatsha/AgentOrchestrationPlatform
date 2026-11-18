/**
 * File: useConnectorAccess.ts
 * Added 2026-11-18 (build-connector-framework). What the signed-in user may do with tenant connector definitions,
 * connections and artifacts, in one place. UX only: the server re-checks every call and its 403 is what stops a
 * request, and every view still handles that 403. `connectors.manage` authors (create, draft, import, deprecate, archive,
 * test); `connectors.publish` (tenant Admin by default) publishes and activates; `artifacts.download` downloads;
 * `personas.manage` (the Admin persona) may change the artifact retention.
 */
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';

/** The connector framework's access answers. All false while permissions load or after a failed lookup. */
export interface ConnectorAccess {
  readonly canManage: boolean;
  readonly canPublish: boolean;
  readonly canDownloadArtifacts: boolean;
  readonly canSetRetention: boolean;
}

/**
 * Reads the connector framework permissions.
 * @returns The access flags.
 */
export function useConnectorAccess(): ConnectorAccess {
  return {
    canManage: useHasPermission(PERMISSIONS.connectorsManage),
    canPublish: useHasPermission(PERMISSIONS.connectorsPublish),
    canDownloadArtifacts: useHasPermission(PERMISSIONS.artifactsDownload),
    canSetRetention: useHasPermission(PERMISSIONS.personasManage),
  };
}
