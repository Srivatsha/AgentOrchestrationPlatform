// File: BoundNodePropertyEditor.tsx
// NodePropertyEditor plus the one thing it cannot fetch itself: the assets visible to the workflow.
// Kept as a thin wrapper (rather than calling the assets hook inside NodePropertyEditor) so the
// editor stays a pure, provider-free component that its tests render directly.
//
// Asset scope: the runner resolves {{assets.X}} with project-overrides-tenant, so the picker lists
// the tenant-level assets (no project) AND the selected project's own. The list endpoint with no
// project filter returns every project's assets, hence the client-side narrowing below.
// Updated 2026-11-27 (build-project-connections-b): also supplies the reader of a pinned connector definition version's manifest, for a Run tool step's Output line.
// Updated 2026-11-28 (build-queue-dispatch): also supplies the work queue client and whether the workflow has a Queue trigger (its End step then offers a Result).

import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { useAssets } from '../../hooks/useAssets';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { NodePropertyEditor, type NodePropertyEditorProps } from './NodePropertyEditor';

/** Same props as {@link NodePropertyEditor}; assets are supplied here. `workflowId` (optional) lets the editor look up the workflow's triggers. */
export type BoundNodePropertyEditorProps = Omit<NodePropertyEditorProps, 'assets' | 'agentCatalog' | 'toolCatalog' | 'readDefinitionManifest' | 'projectId' | 'tablePreviewClient' | 'canPreviewTable' | 'queueClient' | 'hasQueueTrigger'> & {
  readonly workflowId?: string;
};

/**
 * Reads whether a workflow has a Queue trigger.
 * @param workflowId The workflow, or undefined when not known.
 * @returns True when a Queue trigger exists, false when the list loaded without one, undefined while loading, unknown or when the list could not be read.
 * @remarks Steps: with no workflow id answer undefined; otherwise list its triggers once per workflow and keep whether one is of type Queue; a failure leaves it undefined (the End step then hides Result unless one is already saved).
 */
function useHasQueueTrigger(workflowId: string | undefined): boolean | undefined {
  const { triggersClient } = useClients();
  const [value, setValue] = useState<boolean | undefined>(undefined);
  useEffect(() => {
    setValue(undefined);
    if (!workflowId) return;
    let cancelled = false;
    triggersClient
      .list(workflowId)
      .then((list) => {
        if (!cancelled) setValue(list.some((t) => t.triggerType === 'Queue'));
      })
      .catch(() => {
        if (!cancelled) setValue(undefined);
      });
    return () => {
      cancelled = true;
    };
  }, [triggersClient, workflowId]);
  return value;
}

/** The property editor wired to the live asset list. */
export function BoundNodePropertyEditor({ workflowId, ...props }: BoundNodePropertyEditorProps) {
  const { projectId: selectedProjectId } = useProjectScope();
  const { assets, isLoading, error } = useAssets(null);
  const { agentCatalogClient, toolCatalogClient, connectorDefinitionsClient, tablePreviewClient, queueClient } = useClients();
  const canAuthor = useHasPermission(PERMISSIONS.workflowsAuthor);
  const hasQueueTrigger = useHasQueueTrigger(workflowId);
  const readDefinitionManifest = useCallback((versionId: string) => connectorDefinitionsClient.getVersion(versionId).then((v) => v.manifestJson), [connectorDefinitionsClient]);

  const visible = isLoading || error ? undefined : assets.filter((a) => a.projectId === null || a.projectId === selectedProjectId);
  return <NodePropertyEditor {...props} assets={visible} agentCatalog={agentCatalogClient} toolCatalog={toolCatalogClient} readDefinitionManifest={readDefinitionManifest} projectId={selectedProjectId} tablePreviewClient={tablePreviewClient} canPreviewTable={canAuthor} queueClient={queueClient} hasQueueTrigger={hasQueueTrigger} />;
}
