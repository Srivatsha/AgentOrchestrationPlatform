// File: dots.test.tsx
// Proves the dot toggle: shown by default, remembered across mounts, and safe when storage throws;
// and that the grid is an SVG pattern in canvas units.

import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, renderHook } from '@testing-library/react';
import { DOT_SPACING, DotGrid, readDotsPreference, useDotsPreference } from './dots';

const KEY = 'test.flow.dots';

afterEach(() => {
  window.localStorage.clear();
  vi.restoreAllMocks();
});

describe('useDotsPreference', () => {
  it('is on by default', () => {
    const { result } = renderHook(() => useDotsPreference(KEY));
    expect(result.current[0]).toBe(true);
  });

  it('remembers a switch-off across a fresh mount', () => {
    const first = renderHook(() => useDotsPreference(KEY));
    act(() => first.result.current[1](false));
    expect(first.result.current[0]).toBe(false);
    first.unmount();
    const second = renderHook(() => useDotsPreference(KEY));
    expect(second.result.current[0]).toBe(false);
  });

  it('remembers a switch back on', () => {
    window.localStorage.setItem(KEY, '0');
    const { result } = renderHook(() => useDotsPreference(KEY));
    act(() => result.current[1](true));
    expect(window.localStorage.getItem(KEY)).toBe('1');
    expect(readDotsPreference(KEY)).toBe(true);
  });

  it('still works, with the default, when storage throws', () => {
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    const { result } = renderHook(() => useDotsPreference(KEY));
    expect(result.current[0]).toBe(true);
    act(() => result.current[1](false));
    expect(result.current[0]).toBe(false);
  });
});

describe('DotGrid', () => {
  it('fills the canvas with a user-space pattern so the dots move and zoom with the content', () => {
    const { container } = render(
      <svg>
        <DotGrid width={800} height={600} />
      </svg>,
    );
    const pattern = container.querySelector('pattern');
    expect(pattern?.getAttribute('patternUnits')).toBe('userSpaceOnUse');
    expect(pattern?.getAttribute('width')).toBe(String(DOT_SPACING));
    const rect = container.querySelector('rect');
    expect(rect?.getAttribute('width')).toBe('800');
    expect(rect?.getAttribute('fill')).toBe(`url(#${pattern?.id})`);
  });
});
