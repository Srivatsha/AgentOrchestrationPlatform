/**
 * File: StudioCanvasHeader.test.tsx
 * Tests for the canvas page header: breadcrumb back to the list, name with the Draft chip, the three tabs (Canvas, Versions, Comments; no Triggers) with a plain link to the workflow's triggers in
 * Environments (and that picking one is reported), the header actions (Test run, Save, Request promotion with the toolbar's own handlers, test ids and disabled reasons),
 * and that the toolbar leaves those actions out when the header carries them. Decorative icons are aria-hidden.
 */
import { describe, expect, it, vi } from 'vitest';
import { MemoryRouter } from 'react-router-dom';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { StudioCanvasHeader } from './StudioCanvasHeader';
import { StudioLifecycleActions, StudioToolbar, type StudioLifecycleActionsProps, type StudioToolbarProps } from '../Toolbar/StudioToolbar';

/** Builds lifecycle props for an open, idle workflow. */
const actionProps = (over: Partial<StudioLifecycleActionsProps> = {}): StudioLifecycleActionsProps => ({
  canAuthor: true,
  canStartRun: true,
  blockingIssueCount: 0,
  draftLoading: false,
  conflictActive: false,
  publishState: { kind: 'idle' },
  autosaveStatus: { kind: 'idle' },
  hasWorkflow: true,
  testRunState: { kind: 'idle' },
  onSaveVersion: () => {},
  onTestRun: () => {},
  onPromote: () => {},
  ...over,
});

/** Toolbar props for an open, idle workflow with no-op handlers. */
const baseToolbar: StudioToolbarProps = {
    canUndo: false,
    canRedo: false,
    onUndo: () => {},
    onRedo: () => {},
    connectMode: false,
    onToggleConnectMode: () => {},
    blockingIssueCount: 0,
    onSaveVersion: () => {},
    canAuthor: true,
    canStartRun: true,
    publishState: { kind: 'idle' },
    onLoadSample: () => {},
    layoutDirection: 'horizontal',
    onToggleLayoutDirection: () => {},
    configDrawerOpen: false,
    onToggleConfigDrawer: () => {},
    autosaveStatus: { kind: 'idle' },
    conflictActive: false,
    hasWorkflow: true,
    onTestRun: () => {},
    testRunState: { kind: 'idle' },
    onPromote: () => {},
};

describe('StudioCanvasHeader', () => {
  it('shows one row: breadcrumb back to the list, the name, the Draft chip, the info button, the three tabs and the actions', () => {
    const onTabChange = vi.fn();
    render(
      <MemoryRouter>
        <StudioCanvasHeader listHref="/workflow-studio?projectId=p1" name="Invoice Processing" projectName="Claims" triggersHref="/release/workflows/wf-1?tab=triggers" actions={<span>actions</span>} tab="canvas" onTabChange={onTabChange} />
      </MemoryRouter>,
    );
    expect(screen.getByRole('link', { name: 'Workflow Studio' }).getAttribute('href')).toBe('/workflow-studio?projectId=p1');
    expect(screen.getByRole('heading', { level: 1, name: /Invoice Processing/ })).toBeTruthy();
    expect(screen.getByTestId('status-chip').textContent).toBe('Draft');
    const tabs = screen.getAllByRole('tab');
    expect(tabs.map((t) => t.textContent)).toEqual(['Canvas', 'Versions', 'Comments']);
    // The project and triggers lines are no longer in the band; they live in the info popover.
    expect(screen.queryByText('Project Claims')).toBeNull();
    expect(screen.queryByRole('link', { name: 'Triggers are set in Environments' })).toBeNull();
    expect(screen.getAllByRole('banner').length).toBe(1);
    expect(screen.getByRole('group', { name: 'Workflow actions' }).textContent).toBe('actions');
    expect(tabs[0].getAttribute('aria-selected')).toBe('true');
    fireEvent.click(screen.getByRole('tab', { name: 'Versions' }));
    expect(onTabChange).toHaveBeenCalledWith('versions');
  });

  it('the info button exposes the project and the triggers link, and Esc closes it as a handled event', () => {
    render(
      <MemoryRouter>
        <StudioCanvasHeader listHref="/workflow-studio" name="W" projectName="Claims" triggersHref="/release/workflows/wf-1?tab=triggers" actions={null} tab="canvas" onTabChange={() => {}} />
      </MemoryRouter>,
    );
    const info = screen.getByRole('button', { name: 'About this workflow' });
    expect(info.getAttribute('aria-expanded')).toBe('false');
    fireEvent.click(info);
    expect(info.getAttribute('aria-expanded')).toBe('true');
    expect(screen.getByText('Project Claims')).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Triggers are set in Environments' }).getAttribute('href')).toBe('/release/workflows/wf-1?tab=triggers');
    const notPrevented = fireEvent.keyDown(info, { key: 'Escape' });
    expect(notPrevented).toBe(false);
    expect(screen.queryByText('Project Claims')).toBeNull();
  });

  it('puts Test run, Save and Request promotion in the actions, wired to the given handlers', () => {
    const onTestRun = vi.fn();
    const onSaveVersion = vi.fn();
    const onPromote = vi.fn();
    render(
      <MemoryRouter>
        <StudioCanvasHeader listHref="/workflow-studio" name="W" actions={<StudioLifecycleActions {...actionProps({ onTestRun, onSaveVersion, onPromote })} />} tab="canvas" onTabChange={() => {}} />
      </MemoryRouter>,
    );
    const group = screen.getByRole('group', { name: 'Workflow actions' });
    fireEvent.click(within(group).getByRole('button', { name: 'Test run' }));
    fireEvent.click(within(group).getByRole('button', { name: 'Save' }));
    fireEvent.click(within(group).getByRole('button', { name: 'Request promotion' }));
    expect(onTestRun).toHaveBeenCalledTimes(1);
    expect(onSaveVersion).toHaveBeenCalledTimes(1);
    expect(onPromote).toHaveBeenCalledTimes(1);
    expect(within(group).queryByRole('button', { name: 'Validate' })).toBeNull();
    group.querySelectorAll('svg').forEach((s) => expect(s.getAttribute('aria-hidden')).toBe('true'));
  });

  it('keeps the existing permission and blocking rules on the header actions', () => {
    render(<StudioLifecycleActions {...actionProps({ canAuthor: false, canStartRun: false, blockingIssueCount: 2 })} />);
    expect((screen.getByTestId('publish-button') as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByTestId('test-run-button') as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getByTestId('publish-button').getAttribute('title')).toContain('do not allow saving');
  });

  it('is left out of the toolbar when the header carries the lifecycle actions', () => {
    const { unmount } = render(
      <MemoryRouter>
        <StudioToolbar {...baseToolbar} />
      </MemoryRouter>,
    );
    expect(screen.getByTestId('test-run-button')).toBeTruthy();
    unmount();
    render(
      <MemoryRouter>
        <StudioToolbar {...baseToolbar} lifecycleInHeader />
      </MemoryRouter>,
    );
    expect(screen.queryByTestId('test-run-button')).toBeNull();
    expect(screen.queryByTestId('publish-button')).toBeNull();
    expect(screen.queryByTestId('promote-button')).toBeNull();
    expect(screen.getByRole('button', { name: 'Undo' })).toBeTruthy();
  });

  it('the toolbar is one row: + Add node, Connect and direction, then Focus and More, wired to their handlers', () => {
    const onAddNode = vi.fn();
    const onToggleFocus = vi.fn();
    render(
      <MemoryRouter>
        <StudioToolbar {...baseToolbar} lifecycleInHeader onAddNode={onAddNode} onToggleFocus={onToggleFocus} />
      </MemoryRouter>,
    );
    const bar = screen.getByRole('toolbar', { name: 'Studio toolbar' });
    const labels = within(bar).getAllByRole('button').map((b) => b.textContent?.trim());
    expect(labels).toEqual(['Undo', 'Redo', 'Add node', 'Connect', '→ Horizontal', 'Focus', 'More ▾']);
    fireEvent.click(within(bar).getByRole('button', { name: 'Add node' }));
    fireEvent.click(within(bar).getByRole('button', { name: 'Focus' }));
    expect(onAddNode).toHaveBeenCalledTimes(1);
    expect(onToggleFocus).toHaveBeenCalledTimes(1);
  });
});
