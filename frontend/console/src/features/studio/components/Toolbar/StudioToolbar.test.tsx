/**
 * File: StudioToolbar.test.tsx
 * Component tests for Studio's conflict banner and reduced toolbar (Connect, Layout, Test run,
 * Promote..., Save, More). Split out of the old versionPanels.test.tsx when the version and promotion
 * panels moved to the release console.
 * Updated 2026-11-11 (build-user-docs): covers the optional "?" help link.
 */
import { describe, expect, it, vi } from 'vitest';
import { MemoryRouter } from 'react-router-dom';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { StudioToolbar, type StudioToolbarProps } from './StudioToolbar';
import { ConflictBanner } from '../Versions/ConflictBanner';

describe('ConflictBanner', () => {
  it('offers both explicit choices and reports a failed resolution', () => {
    const onReload = vi.fn();
    const onSaveMine = vi.fn();
    render(<ConflictBanner message="Newer version v4 exists." busy={false} resolveError="Try again." onReloadLatest={onReload} onSaveMine={onSaveMine} />);
    expect(screen.getByRole('alert').textContent).toContain('Autosave is paused');
    expect(screen.getByText('Try again.')).toBeTruthy();
    fireEvent.click(screen.getByText('Reload latest (discard my changes)'));
    fireEvent.click(screen.getByText('Save mine as a new version anyway'));
    expect(onReload).toHaveBeenCalledTimes(1);
    expect(onSaveMine).toHaveBeenCalledTimes(1);
  });

  it('disables both choices while one is in flight', () => {
    render(<ConflictBanner message="m" busy resolveError={null} onReloadLatest={() => {}} onSaveMine={() => {}} />);
    expect((screen.getByText('Reload latest (discard my changes)') as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByText('Save mine as a new version anyway') as HTMLButtonElement).disabled).toBe(true);
  });
});

describe('StudioToolbar', () => {
  /**
   * Builds toolbar props for a workflow that is open and idle, with no-op handlers.
   * @param over Props to override.
   * @returns A complete props object.
   */
  const props = (over: Partial<StudioToolbarProps> = {}): StudioToolbarProps => ({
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
    ...over,
  });

  it('shows a "Help for this page" link to the guide only when `help` is given', () => {
    const { unmount } = render(
      <MemoryRouter>
        <StudioToolbar {...props({ help: 'workflow-studio' })} />
      </MemoryRouter>,
    );
    expect(screen.getByRole('link', { name: 'Help for this page' })).toHaveAttribute('href', '/help/workflow-studio');
    unmount();
    render(<StudioToolbar {...props()} />);
    expect(screen.queryByRole('link', { name: 'Help for this page' })).toBeNull();
  });

  it('calls the save action "Save version", never "Publish", and wraps instead of widening the page', () => {
    render(<StudioToolbar {...props()} />);
    expect(screen.getByText('Save version')).toBeTruthy();
    expect(screen.queryByText('Publish')).toBeNull();
    expect(screen.getByRole('toolbar').className).toContain('flex-wrap');
  });

  it('shows only Undo, Redo, Connect, Layout, Test run, Promote..., Save version and More in the bar', () => {
    render(<StudioToolbar {...props()} />);
    const labels = within(screen.getByRole('toolbar'))
      .getAllByRole('button')
      .map((b) => b.textContent?.trim());
    expect(labels).toEqual(['Undo', 'Redo', 'Connect', '→ Horizontal', 'Test run', 'Promote…', 'Save version', 'More ▾']);
  });

  it('keeps the sample loader, View config and Restore inside the labelled More menu, not the bar', () => {
    const onLoadSample = vi.fn();
    const onToggleConfigDrawer = vi.fn();
    const onOpenRecentVersions = vi.fn();
    render(<StudioToolbar {...props({ onLoadSample, onToggleConfigDrawer, onOpenRecentVersions })} />);
    expect(screen.queryByText(/atlas/i)).toBeNull();
    expect(screen.queryByText('View config')).toBeNull();
    fireEvent.click(screen.getByTestId('more-button'));
    expect(screen.getByText('Sample / dev actions')).toBeTruthy();
    fireEvent.click(screen.getByTestId('config-menuitem'));
    expect(onToggleConfigDrawer).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole('menu')).toBeNull();
    fireEvent.click(screen.getByTestId('more-button'));
    fireEvent.click(screen.getByTestId('versions-menuitem'));
    expect(onOpenRecentVersions).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByTestId('more-button'));
    fireEvent.click(screen.getByText(/Load atlas/));
    expect(onLoadSample).toHaveBeenCalledTimes(1);
  });

  it('Promote... and Test run call their handlers, and both are disabled with no workflow open', () => {
    const onPromote = vi.fn();
    const onTestRun = vi.fn();
    const { rerender } = render(<StudioToolbar {...props({ onPromote, onTestRun })} />);
    fireEvent.click(screen.getByTestId('promote-button'));
    fireEvent.click(screen.getByTestId('test-run-button'));
    expect(onPromote).toHaveBeenCalledTimes(1);
    expect(onTestRun).toHaveBeenCalledTimes(1);
    rerender(<StudioToolbar {...props({ onPromote, onTestRun, hasWorkflow: false })} />);
    expect((screen.getByTestId('promote-button') as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByTestId('test-run-button') as HTMLButtonElement).disabled).toBe(true);
  });

  it('says why a Test run failed and disables the button while it starts', () => {
    const { rerender } = render(<StudioToolbar {...props({ testRunState: { kind: 'failed', message: 'Nothing is promoted to Dev yet.' } })} />);
    expect(screen.getByTestId('test-run-error').textContent).toContain('Nothing is promoted to Dev yet.');
    rerender(<StudioToolbar {...props({ testRunState: { kind: 'starting' } })} />);
    expect((screen.getByTestId('test-run-button') as HTMLButtonElement).disabled).toBe(true);
  });

  it('disables Save version while the draft is loading and says why', () => {
    const { rerender } = render(<StudioToolbar {...props({ draftLoading: true })} />);
    const save = screen.getByTestId('publish-button') as HTMLButtonElement;
    expect(save.disabled).toBe(true);
    expect(save.title).toMatch(/Loading the draft/);
    rerender(<StudioToolbar {...props({ draftLoading: false })} />);
    expect((screen.getByTestId('publish-button') as HTMLButtonElement).disabled).toBe(false);
  });

  it('blocks Save version while a conflict is unresolved and says why', () => {
    render(<StudioToolbar {...props({ conflictActive: true })} />);
    const save = screen.getByTestId('publish-button') as HTMLButtonElement;
    expect(save.disabled).toBe(true);
    expect(save.title).toMatch(/Resolve the conflict/);
  });

  it('disables Save version without the author permission and says why, and never calls the save handler', () => {
    const onSaveVersion = vi.fn();
    render(<StudioToolbar {...props({ canAuthor: false, onSaveVersion })} />);
    const save = screen.getByTestId('publish-button') as HTMLButtonElement;
    expect(save.disabled).toBe(true);
    expect(save.title).toContain('do not allow saving workflows (');
    fireEvent.click(save);
    expect(onSaveVersion).not.toHaveBeenCalled();
  });

  it('disables Test run without the run-start permission and says why, and never calls the run handler', () => {
    const onTestRun = vi.fn();
    render(<StudioToolbar {...props({ canStartRun: false, onTestRun })} />);
    const run = screen.getByTestId('test-run-button') as HTMLButtonElement;
    expect(run.disabled).toBe(true);
    expect(run.title).toContain('do not allow starting runs (');
    fireEvent.click(run);
    expect(onTestRun).not.toHaveBeenCalled();
  });
});
