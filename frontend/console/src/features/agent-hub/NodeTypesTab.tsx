/**
 * File: NodeTypesTab.tsx
 * Added 2026-11-13 (build-library-console); rebuilt 2026-11-14 (build-connector-operations-catalog). The Agent Hub's
 * Node types tab: the node type reference, read from the server's descriptor list (`GET /api/v1/node-types`) through
 * a narrow client, not from the Studio registry, so Agent Hub and Workflow Studio show one source. Read only: a node
 * type is added by code, following the developer guide.
 */
import { NodeTypeReference } from './nodetypes/NodeTypeReference';
import { ReadOnlyNote } from '@/shared/ui';

/**
 * The Node types tab.
 * @returns A read-only note and the filterable table with details drawer (which has its own loading, empty, error and forbidden states).
 */
export function NodeTypesTab() {
  return (
    <section aria-label="Node types" className="flex flex-col gap-3">
      <ReadOnlyNote>These are the steps the platform can run. Workflow Studio places them on a canvas; they cannot be edited here.</ReadOnlyNote>
      <NodeTypeReference urlState />
    </section>
  );
}
