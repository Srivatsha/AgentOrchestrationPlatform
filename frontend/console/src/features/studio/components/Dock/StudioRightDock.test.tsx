/**
 * File: StudioRightDock.test.tsx
 * Added 2026-11-15 (build-console-nav-consolidation). Component tests for Workflow Studio's right dock: Properties | Assistant tabs
 * (both panels stay mounted), the split view and its divider limits, width resize limits (drag and keyboard), collapse to an icon strip
 * and reopen from it, the automatic switches (selection to Properties, an AI prompt to Assistant, split left alone), per-user
 * persistence, the narrow-screen drawer, and the no-assistant case.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { StudioRightDock } from './StudioRightDock';
import { DOCK_MAX_WIDTH, DOCK_MIN_WIDTH, dockStorageKey } from './dockState';
import { requestAiPrompt, subscribeAiPrompts } from '../../domain/aiEditing/aiPromptBus';

/** Renders the dock with simple stand-in panels. */
function renderDock(props: Partial<Parameters<typeof StudioRightDock>[0]> = {}) {
  const ui = (p: Partial<Parameters<typeof StudioRightDock>[0]>) => (
    <StudioRightDock
      userId="u1"
      selectionKey={null}
      hasAssistant
      properties={<div>props-body</div>}
      assistant={<div>assistant-body</div>}
      {...p}
    />
  );
  const result = render(ui(props));
  return { ...result, rerenderWith: (p: Partial<Parameters<typeof StudioRightDock>[0]>) => result.rerender(ui({ ...props, ...p })) };
}

/** Makes `window.matchMedia` answer `matches` for every query (jsdom has none). */
function mockMatchMedia(matches: boolean) {
  window.matchMedia = vi.fn((query: string) => ({
    matches,
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  })) as unknown as typeof window.matchMedia;
}

/** The width handle's current width. */
const widthNow = () => Number(screen.getByRole('separator', { name: 'Resize side dock' }).getAttribute('aria-valuenow'));
/** The divider's current Properties share, in percent. */
const ratioNow = () => Number(screen.getByRole('separator', { name: 'Resize Properties and Assistant' }).getAttribute('aria-valuenow'));

beforeEach(() => {
  localStorage.clear();
  // Drain any prompt a previous test left held on the bus.
  subscribeAiPrompts(() => undefined)();
});
afterEach(() => {
  cleanup();
  // @ts-expect-error restoring the jsdom default (no matchMedia)
  delete window.matchMedia;
  vi.restoreAllMocks();
});

describe('tabs', () => {
  it('shows Properties by default, using the whole height, with the Assistant mounted but hidden', () => {
    renderDock();
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Properties', 'Assistant']);
    expect(screen.getByRole('tab', { name: 'Properties' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByText('props-body')).toBeVisible();
    expect(screen.getByText('assistant-body')).not.toBeVisible();
  });

  it('switches to the Assistant and back, keeping both panels mounted', () => {
    renderDock();
    fireEvent.click(screen.getByRole('tab', { name: 'Assistant' }));
    expect(screen.getByText('assistant-body')).toBeVisible();
    expect(screen.getByText('props-body')).not.toBeVisible();
    fireEvent.keyDown(screen.getByRole('tab', { name: 'Assistant' }), { key: 'ArrowLeft' });
    expect(screen.getByText('props-body')).toBeVisible();
  });

  it('offers only Properties, and no split, without the assistant permission', () => {
    renderDock({ hasAssistant: false });
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Properties']);
    expect(screen.queryByRole('button', { name: 'Split view' })).toBeNull();
    expect(screen.queryByText('assistant-body')).toBeNull();
  });
});

describe('split', () => {
  it('shows both panels with a divider, and toggles back to tabs', () => {
    renderDock();
    fireEvent.click(screen.getByRole('button', { name: 'Split view' }));
    expect(screen.getByRole('button', { name: 'Split view' })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByText('props-body')).toBeVisible();
    expect(screen.getByText('assistant-body')).toBeVisible();
    expect(screen.queryByRole('tablist')).toBeNull();
    expect(ratioNow()).toBe(50);
    fireEvent.click(screen.getByRole('button', { name: 'Split view' }));
    expect(screen.getByRole('tablist')).toBeInTheDocument();
  });

  it('moves the divider with the keyboard and stops at 20 and 80 percent', () => {
    renderDock();
    fireEvent.click(screen.getByRole('button', { name: 'Split view' }));
    const divider = screen.getByRole('separator', { name: 'Resize Properties and Assistant' });
    fireEvent.keyDown(divider, { key: 'ArrowDown' });
    expect(ratioNow()).toBe(55);
    for (let i = 0; i < 20; i += 1) fireEvent.keyDown(divider, { key: 'ArrowUp' });
    expect(ratioNow()).toBe(20);
    for (let i = 0; i < 30; i += 1) fireEvent.keyDown(divider, { key: 'ArrowDown' });
    expect(ratioNow()).toBe(80);
  });

  it('drags the divider and clamps to the limits', () => {
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue({ top: 0, height: 400, left: 0, width: 400, right: 400, bottom: 400, x: 0, y: 0, toJSON: () => ({}) });
    renderDock();
    fireEvent.click(screen.getByRole('button', { name: 'Split view' }));
    fireEvent.mouseDown(screen.getByRole('separator', { name: 'Resize Properties and Assistant' }), { clientY: 200 });
    fireEvent.mouseMove(document, { clientY: 160 });
    expect(ratioNow()).toBe(40);
    fireEvent.mouseMove(document, { clientY: 5 });
    expect(ratioNow()).toBe(20);
    fireEvent.mouseMove(document, { clientY: 9999 });
    expect(ratioNow()).toBe(80);
    fireEvent.mouseUp(document);
    fireEvent.mouseMove(document, { clientY: 200 });
    expect(ratioNow()).toBe(80);
  });
});

describe('width resize', () => {
  it('starts at the default width and drags the left edge, within 320 and 720', () => {
    renderDock();
    expect(widthNow()).toBe(384);
    expect(screen.getByTestId('studio-dock')).toHaveStyle({ width: '384px' });
    fireEvent.mouseDown(screen.getByRole('separator', { name: 'Resize side dock' }), { clientX: 1000 });
    fireEvent.mouseMove(document, { clientX: 900 });
    expect(widthNow()).toBe(484);
    fireEvent.mouseMove(document, { clientX: 0 });
    expect(widthNow()).toBe(DOCK_MAX_WIDTH);
    fireEvent.mouseMove(document, { clientX: 5000 });
    expect(widthNow()).toBe(DOCK_MIN_WIDTH);
    fireEvent.mouseUp(document);
  });

  it('resizes with the keyboard', () => {
    renderDock();
    const handle = screen.getByRole('separator', { name: 'Resize side dock' });
    fireEvent.keyDown(handle, { key: 'ArrowLeft' });
    expect(widthNow()).toBe(400);
    fireEvent.keyDown(handle, { key: 'ArrowRight' });
    fireEvent.keyDown(handle, { key: 'ArrowRight' });
    expect(widthNow()).toBe(368);
    fireEvent.keyDown(handle, { key: 'Home' });
    expect(widthNow()).toBe(DOCK_MAX_WIDTH);
    fireEvent.keyDown(handle, { key: 'End' });
    expect(widthNow()).toBe(DOCK_MIN_WIDTH);
  });
});

describe('collapse', () => {
  it('folds to an icon strip and reopens the clicked tab', () => {
    renderDock();
    fireEvent.click(screen.getByRole('button', { name: 'Collapse side dock' }));
    expect(screen.queryByRole('tablist')).toBeNull();
    expect(screen.getByRole('complementary', { name: 'Side dock (collapsed)' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Open Assistant' }));
    expect(screen.getByRole('tab', { name: 'Assistant' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByText('assistant-body')).toBeVisible();
    expect(screen.queryByRole('complementary', { name: 'Side dock (collapsed)' })).toBeNull();
  });

  it('keeps panel state across a collapse (panels stay mounted)', () => {
    renderDock({ properties: <input aria-label="field" defaultValue="" /> });
    fireEvent.change(screen.getByLabelText('field'), { target: { value: 'typed' } });
    fireEvent.click(screen.getByRole('button', { name: 'Collapse side dock' }));
    fireEvent.click(screen.getByRole('button', { name: 'Expand side dock' }));
    expect(screen.getByLabelText('field')).toHaveValue('typed');
  });
});

describe('auto-switching', () => {
  it('brings Properties forward when a node is selected', () => {
    const { rerenderWith } = renderDock();
    fireEvent.click(screen.getByRole('tab', { name: 'Assistant' }));
    rerenderWith({ selectionKey: 'node-1' });
    expect(screen.getByRole('tab', { name: 'Properties' })).toHaveAttribute('aria-selected', 'true');
  });

  it('does not open a collapsed dock on selection, but shows Properties when it is reopened', () => {
    const { rerenderWith } = renderDock();
    fireEvent.click(screen.getByRole('tab', { name: 'Assistant' }));
    fireEvent.click(screen.getByRole('button', { name: 'Collapse side dock' }));
    rerenderWith({ selectionKey: 'node-1' });
    expect(screen.getByRole('complementary', { name: 'Side dock (collapsed)' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Expand side dock' }));
    expect(screen.getByRole('tab', { name: 'Properties' })).toHaveAttribute('aria-selected', 'true');
  });

  it('brings the Assistant forward (and opens the dock) when an AI prompt is requested', () => {
    renderDock();
    expect(screen.getByRole('tab', { name: 'Properties' })).toHaveAttribute('aria-selected', 'true');
    act(() => requestAiPrompt('fix it'));
    // Nothing subscribed to the prompt text here; drain it so it cannot leak into another test.
    subscribeAiPrompts(() => undefined)();
    expect(screen.getByRole('tab', { name: 'Assistant' })).toHaveAttribute('aria-selected', 'true');
  });

  it('leaves a split view alone', () => {
    const { rerenderWith } = renderDock();
    fireEvent.click(screen.getByRole('button', { name: 'Split view' }));
    rerenderWith({ selectionKey: 'node-1' });
    act(() => requestAiPrompt('fix it'));
    subscribeAiPrompts(() => undefined)();
    expect(screen.queryByRole('tablist')).toBeNull();
    expect(screen.getByText('props-body')).toBeVisible();
    expect(screen.getByText('assistant-body')).toBeVisible();
  });
});

describe('persistence', () => {
  it('remembers tab, split, divider, width and collapsed per user', () => {
    const first = renderDock();
    fireEvent.click(screen.getByRole('button', { name: 'Split view' }));
    fireEvent.keyDown(screen.getByRole('separator', { name: 'Resize Properties and Assistant' }), { key: 'ArrowDown' });
    fireEvent.keyDown(screen.getByRole('separator', { name: 'Resize side dock' }), { key: 'ArrowLeft' });
    const stored = JSON.parse(localStorage.getItem(dockStorageKey('u1')) ?? '{}');
    expect(stored).toMatchObject({ split: true, width: 400, collapsed: false });
    expect(stored.splitRatio).toBeCloseTo(0.55);
    first.unmount();

    renderDock();
    expect(screen.getByRole('button', { name: 'Split view' })).toHaveAttribute('aria-pressed', 'true');
    expect(widthNow()).toBe(400);
    expect(ratioNow()).toBe(55);
    cleanup();

    renderDock({ userId: 'someone-else' });
    expect(widthNow()).toBe(384);
    expect(screen.getByRole('button', { name: 'Split view' })).toHaveAttribute('aria-pressed', 'false');
  });

  it('remembers a collapsed dock and the tab', () => {
    const first = renderDock();
    fireEvent.click(screen.getByRole('tab', { name: 'Assistant' }));
    fireEvent.click(screen.getByRole('button', { name: 'Collapse side dock' }));
    first.unmount();
    renderDock();
    expect(screen.getByRole('complementary', { name: 'Side dock (collapsed)' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Expand side dock' }));
    expect(screen.getByRole('tab', { name: 'Assistant' })).toHaveAttribute('aria-selected', 'true');
  });

  it('works with safe defaults when storage is unavailable', () => {
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    renderDock();
    expect(widthNow()).toBe(384);
    fireEvent.click(screen.getByRole('tab', { name: 'Assistant' }));
    expect(screen.getByText('assistant-body')).toBeVisible();
  });
});

describe('narrow screens', () => {
  it('starts as a closed drawer with an icon strip, opens as a slide-over, and closes with Escape, the button or the backdrop', () => {
    mockMatchMedia(true);
    renderDock();
    expect(screen.getByRole('complementary', { name: 'Side dock (collapsed)' })).toBeInTheDocument();
    expect(screen.queryByRole('separator', { name: 'Resize side dock' })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Open Assistant' }));
    expect(screen.getByTestId('studio-dock').className).toContain('fixed');
    expect(screen.getByText('assistant-body')).toBeVisible();
    expect(screen.queryByRole('separator', { name: 'Resize side dock' })).toBeNull();
    fireEvent.keyDown(document, { key: 'Escape' });
    expect(screen.getByRole('complementary', { name: 'Side dock (collapsed)' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Open Properties' }));
    fireEvent.click(screen.getByRole('button', { name: 'Close side dock' }));
    expect(screen.getByRole('complementary', { name: 'Side dock (collapsed)' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Open Properties' }));
    fireEvent.click(screen.getByTestId('dock-backdrop'));
    expect(screen.getByRole('complementary', { name: 'Side dock (collapsed)' })).toBeInTheDocument();
  });

  it('does not open the drawer on selection, and does not persist the drawer state', () => {
    mockMatchMedia(true);
    const { rerenderWith } = renderDock();
    rerenderWith({ selectionKey: 'node-1' });
    expect(screen.getByRole('complementary', { name: 'Side dock (collapsed)' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Open Properties' }));
    expect(JSON.parse(localStorage.getItem(dockStorageKey('u1')) ?? '{}').collapsed).toBe(false);
  });
});
