// File: BoundNodePropertyEditor.tsx
// NodePropertyEditor plus the one thing it cannot fetch itself: the assets visible to the workflow.
// Kept as a thin wrapper (rather than calling the assets hook inside NodePropertyEditor) so the
// editor stays a pure, provider-free component that its tests render directly.
//
// Asset scope: the runner resolves {{assets.X}} with project-overrides-tenant, so the picker lists
// the tenant-level assets (no project) AND the selected project's own. The list endpoint with no
// project filter returns every project's assets, hence the client-side narrowing below.

import { useClients } from '../../../clients/ClientProvider';
import { useAssets } from '../../../hooks/useAssets';
import { useProjectScope } from '../../../projects/useProjectScope';
import { NodePropertyEditor, type NodePropertyEditorProps } from './NodePropertyEditor';

/** Same props as {@link NodePropertyEditor}; assets are supplied here. */
export type BoundNodePropertyEditorProps = Omit<NodePropertyEditorProps, 'assets' | 'agentCatalog' | 'toolCatalog' | 'projectId'>;

/** The property editor wired to the live asset list. */
export function BoundNodePropertyEditor(props: BoundNodePropertyEditorProps) {
  const { projectId: selectedProjectId } = useProjectScope();
  const { assets, isLoading, error } = useAssets(null);
  const { agentCatalogClient, toolCatalogClient } = useClients();

  const visible = isLoading || error ? undefined : assets.filter((a) => a.projectId === null || a.projectId === selectedProjectId);
  return <NodePropertyEditor {...props} assets={visible} agentCatalog={agentCatalogClient} toolCatalog={toolCatalogClient} projectId={selectedProjectId} />;
}
