// File: BoundNodePropertyEditor.tsx
// NodePropertyEditor plus the one thing it cannot fetch itself: the assets visible to the workflow.
// Kept as a thin wrapper (rather than calling the assets hook inside NodePropertyEditor) so the
// editor stays a pure, provider-free component that its tests render directly.
//
// Asset scope: the runner resolves {{assets.X}} with project-overrides-tenant, so the picker lists
// the tenant-level assets (no project) AND the selected project's own. The list endpoint with no
// project filter returns every project's assets, hence the client-side narrowing below.
// Updated 2026-11-27 (build-project-connections-b): also supplies the reader of a pinned connector definition version's manifest, for a Run tool step's Output line.

import { useCallback } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { useAssets } from '../../hooks/useAssets';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { NodePropertyEditor, type NodePropertyEditorProps } from './NodePropertyEditor';

/** Same props as {@link NodePropertyEditor}; assets are supplied here. */
export type BoundNodePropertyEditorProps = Omit<NodePropertyEditorProps, 'assets' | 'agentCatalog' | 'toolCatalog' | 'readDefinitionManifest' | 'projectId' | 'tablePreviewClient' | 'canPreviewTable'>;

/** The property editor wired to the live asset list. */
export function BoundNodePropertyEditor(props: BoundNodePropertyEditorProps) {
  const { projectId: selectedProjectId } = useProjectScope();
  const { assets, isLoading, error } = useAssets(null);
  const { agentCatalogClient, toolCatalogClient, connectorDefinitionsClient, tablePreviewClient } = useClients();
  const canAuthor = useHasPermission(PERMISSIONS.workflowsAuthor);
  const readDefinitionManifest = useCallback((versionId: string) => connectorDefinitionsClient.getVersion(versionId).then((v) => v.manifestJson), [connectorDefinitionsClient]);

  const visible = isLoading || error ? undefined : assets.filter((a) => a.projectId === null || a.projectId === selectedProjectId);
  return <NodePropertyEditor {...props} assets={visible} agentCatalog={agentCatalogClient} toolCatalog={toolCatalogClient} readDefinitionManifest={readDefinitionManifest} projectId={selectedProjectId} tablePreviewClient={tablePreviewClient} canPreviewTable={canAuthor} />;
}
