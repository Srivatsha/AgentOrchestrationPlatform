/**
 * File: dockState.test.ts
 * Added 2026-11-15 (build-console-nav-consolidation). Proves the dock's size limits and its per-user storage: clamping, defaults for
 * missing or corrupt data, separate users, and that blocked storage is survived (try/catch) in both directions.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  DEFAULT_DOCK_STATE,
  DOCK_MAX_WIDTH,
  DOCK_MIN_WIDTH,
  clampDockWidth,
  clampSplitRatio,
  dockStorageKey,
  loadDockState,
  saveDockState,
} from './dockState';

beforeEach(() => localStorage.clear());
afterEach(() => vi.restoreAllMocks());

describe('dock limits', () => {
  it('clamps the width to 320..720 and rounds it', () => {
    expect(clampDockWidth(10)).toBe(DOCK_MIN_WIDTH);
    expect(clampDockWidth(5000)).toBe(DOCK_MAX_WIDTH);
    expect(clampDockWidth(400.6)).toBe(401);
    expect(clampDockWidth(Number.NaN)).toBe(DEFAULT_DOCK_STATE.width);
  });

  it('clamps the split ratio to 0.2..0.8', () => {
    expect(clampSplitRatio(0)).toBe(0.2);
    expect(clampSplitRatio(1)).toBe(0.8);
    expect(clampSplitRatio(0.4)).toBe(0.4);
    expect(clampSplitRatio(Number.NaN)).toBe(0.5);
  });
});

describe('dock persistence', () => {
  it('gives defaults when nothing is stored', () => {
    expect(loadDockState('u1')).toEqual(DEFAULT_DOCK_STATE);
  });

  it('round-trips a layout per user', () => {
    saveDockState('u1', { tab: 'assistant', split: true, splitRatio: 0.3, width: 500, collapsed: true });
    expect(loadDockState('u1')).toEqual({ tab: 'assistant', split: true, splitRatio: 0.3, width: 500, collapsed: true });
    expect(loadDockState('u2')).toEqual(DEFAULT_DOCK_STATE);
    expect(dockStorageKey('u1')).not.toBe(dockStorageKey('u2'));
  });

  it('clamps and repairs out-of-range or wrongly typed stored values', () => {
    localStorage.setItem(dockStorageKey('u1'), JSON.stringify({ tab: 'bogus', split: 'yes', splitRatio: 9, width: 1, collapsed: 1 }));
    expect(loadDockState('u1')).toEqual({ ...DEFAULT_DOCK_STATE, splitRatio: 0.8, width: DOCK_MIN_WIDTH });
  });

  it('gives defaults for unparseable data', () => {
    localStorage.setItem(dockStorageKey('u1'), '{not json');
    expect(loadDockState('u1')).toEqual(DEFAULT_DOCK_STATE);
    localStorage.setItem(dockStorageKey('u1'), 'null');
    expect(loadDockState('u1')).toEqual(DEFAULT_DOCK_STATE);
  });

  it('survives storage that throws, on read and on write', () => {
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    expect(loadDockState('u1')).toEqual(DEFAULT_DOCK_STATE);
    expect(() => saveDockState('u1', DEFAULT_DOCK_STATE)).not.toThrow();
  });
});
