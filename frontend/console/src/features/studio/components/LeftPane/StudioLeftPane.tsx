/**
 * File: StudioLeftPane.tsx
 * Added 2026-11-24 (build-console-polish part 3, step 2). The canvas page's left column as in the approved mockup: a "Steps"
 * palette (every registered node type with its icon; picking one adds a disconnected node, the same as the modal palette).
 * Updated 2026-11-25 (owner, final polish): the "Project" tab (workflows browser) is gone; workflows are opened from the
 * Workflow Studio list, and the project shows only in the page header subtitle.
 */
import { NodePalette, type NodePaletteProps } from '../Palette/NodePalette';

/** Props of {@link StudioLeftPane}. */
export type StudioLeftPaneProps = Pick<NodePaletteProps, 'nodeTypes' | 'onAddNode' | 'catalogStatus' | 'catalogErrorMessage'>;

/**
 * Renders the left column.
 * @param props See {@link StudioLeftPaneProps}.
 * @returns A fixed-width column holding the Steps palette.
 * @remarks Steps: render the palette (it carries its own heading) in the column.
 */
export function StudioLeftPane(props: StudioLeftPaneProps) {
  return (
    <div className="flex min-h-0 w-64 flex-none flex-col border-r border-line bg-surface-2">
      <div className="min-h-0 flex-1 overflow-hidden">
        <NodePalette {...props} />
      </div>
    </div>
  );
}
