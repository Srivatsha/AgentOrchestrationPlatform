/**
 * File: useFocusMode.ts
 * Added 2026-11-25 (build-canvas-connectors, pass C). A tiny shared "focus mode" flag: while it is on, the app shell hides its left nav
 * and application header so a page (today only Workflow Studio's canvas) can use the whole window. It is a module-level store read with
 * `useSyncExternalStore`, so the page that sets it and the shell that reads it need no provider or prop between them. The flag is not
 * persisted: a reload, or leaving the page that set it, always returns to the normal layout.
 */
import { useSyncExternalStore } from 'react';

let focusOn = false;
const listeners = new Set<() => void>();

/**
 * Turns focus mode on or off.
 * @param on The new value.
 * @remarks
 * Steps:
 * 1. Do nothing when the value is unchanged.
 * 2. Store it, then tell every subscribed component to re-read it.
 */
export function setFocusMode(on: boolean): void {
  if (focusOn === on) return;
  focusOn = on;
  listeners.forEach((l) => l());
}

/** Subscribes to changes; returns the unsubscribe function (the `useSyncExternalStore` contract). */
function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

/**
 * Reads focus mode and re-renders when it changes.
 * @returns `true` while a page has asked the shell to hide its chrome.
 */
export function useFocusMode(): boolean {
  return useSyncExternalStore(subscribe, () => focusOn, () => false);
}
