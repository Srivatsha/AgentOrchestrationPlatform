/**
 * File: StudioLeftPane.tsx
 * Added 2026-11-24 (build-console-polish part 3, step 2). The canvas page's left column as in the approved mockup: a "Steps"
 * palette (every registered node type with its icon; picking one adds a disconnected node, the same as the modal palette) with
 * the project's workflows, assets and queues browser one tab away. The two panels are the existing components, unchanged.
 */
import { useState, type ReactNode } from 'react';
import { Tabs } from '@/shared/ui';
import { NodePalette, type NodePaletteProps } from '../Palette/NodePalette';

/** Props of {@link StudioLeftPane}. */
export interface StudioLeftPaneProps extends Pick<NodePaletteProps, 'nodeTypes' | 'onAddNode' | 'catalogStatus' | 'catalogErrorMessage'> {
  /** The existing project resources browser, shown on the Project tab. */
  readonly resources: ReactNode;
}

/**
 * Renders the left column.
 * @param props See {@link StudioLeftPaneProps}.
 * @returns A fixed-width column with a Steps / Project tab strip.
 * @remarks Steps: hold the tab in local state (Steps first); render the palette or the resources browser under the strip.
 */
export function StudioLeftPane({ resources, ...palette }: StudioLeftPaneProps) {
  const [tab, setTab] = useState<'steps' | 'project'>('steps');
  return (
    <div className="flex min-h-0 w-64 flex-none flex-col border-r border-line bg-surface-2">
      <Tabs
        variant="section"
        label="Left panel"
        tabs={[
          { id: 'steps', label: 'Steps' },
          { id: 'project', label: 'Project' },
        ]}
        value={tab}
        onChange={(id) => setTab(id as 'steps' | 'project')}
        className="flex-none px-2 pt-2"
      />
      <div className="min-h-0 flex-1 overflow-hidden">{tab === 'steps' ? <NodePalette {...palette} /> : resources}</div>
    </div>
  );
}
