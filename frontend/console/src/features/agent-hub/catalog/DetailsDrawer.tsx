/**
 * File: DetailsDrawer.tsx
 * Added 2026-11-15 (build-connector-operations-catalog). The right-hand drawer a catalog table row opens for its full
 * detail (an operation's schemas, a node type's properties and example). It is the shared `Dialog` with
 * `placement="right"`, so it traps focus, closes on Escape, the Close button and a click outside, and returns focus to
 * the button that opened it. `DetailsButton` is the row's last-column button; its accessible name always names the item.
 */
import { Dialog } from '@/shared/ui/Dialog';
import { Button } from '@/shared/ui';
import type { ReactNode } from 'react';

/**
 * The drawer.
 * @param props `title` is the heading (include the item name); `onClose` closes it; `children` is the detail.
 * @returns A modal side drawer.
 */
export function DetailsDrawer({ title, onClose, children }: { title: string; onClose(): void; children: ReactNode }) {
  return (
    <Dialog title={title} onClose={onClose} placement="right" widthClass="max-w-2xl">
      {children}
    </Dialog>
  );
}

/**
 * The row button that opens a drawer.
 * @param props `verb` is the visible word (for example "Schema" or "Details"); `itemName` completes the accessible name; `onOpen` opens the drawer.
 * @returns A small button named "<verb> for <itemName>".
 */
export function DetailsButton({ verb, itemName, onOpen }: { verb: string; itemName: string; onOpen(): void }) {
  return (
    <Button size="sm" variant="secondary" aria-label={`${verb} for ${itemName}`} aria-haspopup="dialog" onClick={onOpen}>
      {verb}
    </Button>
  );
}
