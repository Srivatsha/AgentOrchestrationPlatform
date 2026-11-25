/**
 * File: focusMode.test.tsx
 * Tests for Studio's focus mode and canvas tip (build-canvas-connectors, pass C): the shared flag and the shell hiding its chrome,
 * the focus bar's contents (no Test run or Request promotion), Esc leaving focus but not when something else owns the key
 * (handled event, open dialog or menu, a text field), the dismissible tip including storage that throws, and the real Studio
 * page keeping every bottom-right canvas control in focus mode.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, renderHook, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { AppShell } from '@/app/AppShell';
import { AuthContextTestHarness, ALL_CODES } from '@/features/auth/testHarness';
import { TenantProvider } from '@/features/auth/TenantContext';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { setFocusMode, useFocusMode } from '@/shared/hooks/useFocusMode';
import { WorkflowStudioPage } from '../../pages/WorkflowStudioPage';
import { CanvasTip, canvasTipKey } from '../Canvas/CanvasTip';
import { StudioFocusBar, type StudioFocusBarProps } from './StudioFocusBar';
import { shouldExitFocusOnEscape, useFocusEscape } from './useFocusEscape';

const SESSION = { userId: '11111111-1111-1111-1111-111111111111', tenantId: '22222222-2222-2222-2222-222222222222', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };

/** Focus bar props for an idle draft with no-op handlers. */
const barProps = (over: Partial<StudioFocusBarProps> = {}): StudioFocusBarProps => ({
  name: 'Invoice Processing',
  canUndo: true,
  canRedo: false,
  onUndo: () => {},
  onRedo: () => {},
  onAddNode: () => {},
  connectMode: false,
  onToggleConnectMode: () => {},
  layoutDirection: 'horizontal',
  onToggleLayoutDirection: () => {},
  canAuthor: true,
  blockingIssueCount: 0,
  draftLoading: false,
  conflictActive: false,
  publishState: { kind: 'idle' },
  onSaveVersion: () => {},
  onExit: () => {},
  ...over,
});

beforeEach(() => {
  setFocusMode(false);
  localStorage.clear();
});
afterEach(() => {
  setFocusMode(false);
  vi.restoreAllMocks();
});

describe('focus flag and shell', () => {
  it('the flag is shared and the app shell skips its header and nav while it is on', () => {
    render(
      <AuthContextTestHarness session={SESSION} permissions={ALL_CODES}>
        <ClientProvider>
          <TenantProvider>
            <MemoryRouter initialEntries={['/x']}>
              <Routes>
                <Route path="/" element={<AppShell />}>
                  <Route path="x" element={<div>Page content</div>} />
                </Route>
              </Routes>
            </MemoryRouter>
          </TenantProvider>
        </ClientProvider>
      </AuthContextTestHarness>,
    );
    expect(screen.getByRole('navigation', { name: 'Primary' })).toBeInTheDocument();
    expect(screen.getByRole('banner')).toBeInTheDocument();
    act(() => setFocusMode(true));
    expect(screen.queryByRole('navigation', { name: 'Primary' })).toBeNull();
    expect(screen.queryByRole('banner')).toBeNull();
    expect(screen.getByText('Page content')).toBeInTheDocument();
    act(() => setFocusMode(false));
    expect(screen.getByRole('navigation', { name: 'Primary' })).toBeInTheDocument();
  });

  it('useFocusMode follows setFocusMode', () => {
    const { result } = renderHook(() => useFocusMode());
    expect(result.current).toBe(false);
    act(() => setFocusMode(true));
    expect(result.current).toBe(true);
  });
});

describe('StudioFocusBar', () => {
  it('is one toolbar with the name, status, edit controls, Save and Exit, and no Test run or Request promotion', () => {
    const onExit = vi.fn();
    render(<StudioFocusBar {...barProps({ onExit })} />);
    const bar = screen.getByRole('toolbar', { name: 'Focus toolbar' });
    expect(bar.className).toContain('h-11');
    expect(screen.getByTestId('focus-title').textContent).toBe('Invoice Processing');
    expect(screen.getByTestId('status-chip').textContent).toBe('Draft');
    for (const n of ['Undo', 'Redo', 'Add node', 'Connect', '→ Horizontal', 'Save', 'Exit focus (Esc)']) {
      expect(screen.getByRole('button', { name: n })).toBeInTheDocument();
    }
    expect(screen.queryByRole('button', { name: 'Test run' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Request promotion' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Exit focus (Esc)' }));
    expect(onExit).toHaveBeenCalledTimes(1);
  });

  it('Save keeps the header Save rules', () => {
    render(<StudioFocusBar {...barProps({ blockingIssueCount: 2 })} />);
    expect((screen.getByRole('button', { name: 'Save' }) as HTMLButtonElement).disabled).toBe(true);
  });
});

describe('Esc leaves focus mode', () => {
  /** Mounts the hook with an active flag and returns the exit spy. */
  function mount(active = true) {
    const exit = vi.fn();
    renderHook(() => useFocusEscape(active, exit));
    return exit;
  }

  it('exits on a plain Esc', () => {
    const exit = mount();
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(exit).toHaveBeenCalledTimes(1);
  });

  it('has no listener while focus is off', () => {
    const exit = mount(false);
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(exit).not.toHaveBeenCalled();
  });

  it('ignores other keys and events something already handled', () => {
    const exit = mount();
    fireEvent.keyDown(document.body, { key: 'Enter' });
    expect(shouldExitFocusOnEscape({ key: 'Escape', defaultPrevented: true, target: document.body })).toBe(false);
    expect(exit).not.toHaveBeenCalled();
  });

  it('ignores Esc from an input, a textarea, a select and a contenteditable region', () => {
    const exit = mount();
    document.body.innerHTML = '<input id="i"><textarea id="t"></textarea><select id="s"></select><div id="c" contenteditable="true"></div>';
    for (const id of ['i', 't', 's', 'c']) fireEvent.keyDown(document.getElementById(id) as HTMLElement, { key: 'Escape' });
    expect(exit).not.toHaveBeenCalled();
    document.body.innerHTML = '';
  });

  it('ignores Esc from inside an open dialog, menu or listbox, and while a modal dialog is open', () => {
    const exit = mount();
    document.body.innerHTML = '<div role="menu"><button id="m">x</button></div><div role="listbox"><div id="l" tabindex="0"></div></div>';
    fireEvent.keyDown(document.getElementById('m') as HTMLElement, { key: 'Escape' });
    fireEvent.keyDown(document.getElementById('l') as HTMLElement, { key: 'Escape' });
    document.body.innerHTML = '<div role="dialog" aria-modal="true"></div><button id="b">b</button>';
    fireEvent.keyDown(document.getElementById('b') as HTMLElement, { key: 'Escape' });
    expect(exit).not.toHaveBeenCalled();
    document.body.innerHTML = '';
  });
});

describe('CanvasTip', () => {
  it('shows, dismisses on click and stays dismissed for that user', () => {
    const { unmount } = render(<CanvasTip userId="u1" />);
    expect(screen.getByTestId('canvas-tip').textContent).toContain('hover any node');
    fireEvent.click(screen.getByRole('button', { name: 'Dismiss tip' }));
    expect(screen.queryByTestId('canvas-tip')).toBeNull();
    expect(localStorage.getItem(canvasTipKey('u1'))).toBe('1');
    unmount();
    render(<CanvasTip userId="u1" />);
    expect(screen.queryByTestId('canvas-tip')).toBeNull();
    unmount();
    render(<CanvasTip userId="u2" />);
    expect(screen.getByTestId('canvas-tip')).toBeInTheDocument();
  });

  it('still dismisses for the session when storage throws on read and write', () => {
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    render(<CanvasTip userId="u1" />);
    expect(screen.getByTestId('canvas-tip')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Dismiss tip' }));
    expect(screen.queryByTestId('canvas-tip')).toBeNull();
  });
});

describe('Workflow Studio page in focus mode', () => {
  it('shows the focus bar, hides Test run and Request promotion, keeps the bottom-right controls, and Esc and leaving the page exit', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response('{}', { status: 404 })));
    const view = render(
      <AuthContextTestHarness session={SESSION} permissions={ALL_CODES}>
        <ClientProvider>
          <MemoryRouter initialEntries={['/workflow-studio/canvas']}>
            <Routes>
              <Route path="/workflow-studio/canvas" element={<WorkflowStudioPage />} />
            </Routes>
          </MemoryRouter>
        </ClientProvider>
      </AuthContextTestHarness>,
    );
    expect(screen.getByRole('button', { name: 'Test run' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Request promotion' })).toBeInTheDocument();
    const bottomRight = ['Zoom in', 'Zoom out', 'Find node', 'Fit graph to screen', 'Tidy layout'];
    for (const n of bottomRight) expect(screen.getByLabelText(n)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Focus' }));
    expect(screen.getByRole('toolbar', { name: 'Focus toolbar' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Exit focus (Esc)' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Test run' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Request promotion' })).toBeNull();
    expect(screen.queryByRole('tablist', { name: 'Workflow sections' })).toBeNull();
    for (const n of bottomRight) expect(screen.getByLabelText(n)).toBeInTheDocument();

    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(screen.queryByRole('toolbar', { name: 'Focus toolbar' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Test run' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Focus' }));
    view.unmount();
    let on = true;
    const { result } = renderHook(() => useFocusMode());
    on = result.current;
    expect(on).toBe(false);
    vi.unstubAllGlobals();
  });
});
