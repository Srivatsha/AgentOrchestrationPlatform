/**
 * File: StudioFocusBar.tsx
 * Added 2026-11-25 (build-canvas-connectors, pass C). The single 44px bar shown in Studio's focus mode in place of the page header and
 * the canvas toolbar: workflow name, status, Undo, Redo, + Add node, Connect, direction, Save and "Exit focus (Esc)". Test run and Request
 * promotion are deliberately absent. Presentational: handlers and states come from the page; Save uses the same disabled rules as the
 * header's Save (`saveVersionState`). Tokens only.
 */
import { Button, StatusChip, Toolbar, ToolbarGroup } from '@/shared/ui';
import { IconEdit, IconPlus, IconSave } from '@/shared/ui/icons';
import { saveVersionState, type StudioToolbarProps } from '../Toolbar/StudioToolbar';

/** Props of {@link StudioFocusBar}: the toolbar's own props for the shared controls, plus the exit handler. */
export type StudioFocusBarProps = Pick<
  StudioToolbarProps,
  'canUndo' | 'canRedo' | 'onUndo' | 'onRedo' | 'connectMode' | 'onToggleConnectMode' | 'layoutDirection' | 'onToggleLayoutDirection' | 'canAuthor' | 'blockingIssueCount' | 'draftLoading' | 'conflictActive' | 'publishState' | 'onSaveVersion'
> & {
  /** The workflow's name. */
  readonly name: string;
  /** Opens the node palette ("+ Add node"). */
  readonly onAddNode: () => void;
  /** Leaves focus mode. */
  readonly onExit: () => void;
};

/**
 * Renders the focus bar.
 * @param props See {@link StudioFocusBarProps}.
 * @returns A 44px `role="toolbar"` strip.
 * @remarks
 * Steps:
 * 1. Name and the Draft chip on the left.
 * 2. Undo/Redo, then + Add node, Connect and direction, as in the normal toolbar.
 * 3. Save (same disabled reasons as the header's Save) and "Exit focus (Esc)" at the right.
 */
export function StudioFocusBar(props: StudioFocusBarProps) {
  const { name, canUndo, canRedo, onUndo, onRedo, onAddNode, connectMode, onToggleConnectMode, layoutDirection, onToggleLayoutDirection, onSaveVersion, onExit } = props;
  const save = saveVersionState({
    canAuthor: props.canAuthor,
    draftLoading: props.draftLoading ?? false,
    conflictActive: props.conflictActive,
    blockingIssueCount: props.blockingIssueCount,
    publishState: props.publishState,
  });
  const toggleVariant = (active: boolean) => (active ? 'primary' : 'secondary');
  return (
    <Toolbar label="Focus toolbar" className="h-11 flex-none flex-nowrap gap-2 overflow-hidden border-b border-line bg-surface px-3">
      <span className="min-w-0 max-w-[16rem] truncate text-sm font-semibold text-ink" title={name} data-testid="focus-title">
        {name}
      </span>
      <StatusChip label="Draft" tone="warning" icon={<IconEdit size={12} />} />
      <ToolbarGroup label="History">
        <Button size="sm" onClick={onUndo} disabled={!canUndo} className="flex-shrink-0 whitespace-nowrap">
          Undo
        </Button>
        <Button size="sm" onClick={onRedo} disabled={!canRedo} className="flex-shrink-0 whitespace-nowrap">
          Redo
        </Button>
      </ToolbarGroup>
      <ToolbarGroup label="Canvas">
        <Button size="sm" onClick={onAddNode} className="flex-shrink-0 whitespace-nowrap">
          <IconPlus size={14} /> Add node
        </Button>
        <Button size="sm" onClick={onToggleConnectMode} aria-pressed={connectMode} variant={toggleVariant(connectMode)} className="flex-shrink-0 whitespace-nowrap">
          {connectMode ? 'Connecting…' : 'Connect'}
        </Button>
        <Button size="sm" onClick={onToggleLayoutDirection} aria-pressed={layoutDirection === 'vertical'} variant={toggleVariant(layoutDirection === 'vertical')} className="flex-shrink-0 whitespace-nowrap">
          {layoutDirection === 'horizontal' ? '→ Horizontal' : '↓ Vertical'}
        </Button>
      </ToolbarGroup>
      <div className="min-w-0 flex-1" />
      <Button size="sm" onClick={onSaveVersion} disabled={save.disabled} title={save.title} className="flex-shrink-0 whitespace-nowrap" data-testid="publish-button">
        <IconSave size={14} />
        {props.publishState.kind === 'publishing' ? 'Saving…' : 'Save'}
      </Button>
      <Button size="sm" variant="primary" onClick={onExit} className="flex-shrink-0 whitespace-nowrap" data-testid="exit-focus-button">
        Exit focus (Esc)
      </Button>
    </Toolbar>
  );
}
