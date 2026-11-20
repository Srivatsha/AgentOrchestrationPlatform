/**
 * File: StickyActionBar.tsx
 * Added 2026-11-20 (build-console-polish). The bar that keeps an editor's main actions (Save draft, Publish, Approve) on screen
 * however long or short the page is, and `GuardedButton`, the button that goes in it. A guarded button has three real states,
 * not "faded": ENABLED, DISABLED with the reason written out beside it (and tied to the button with aria-describedby, so a
 * screen reader hears why), and BUSY (disabled, aria-busy, a spinner and a "Saving..." label). The permission and maker-checker
 * rules stay where they were: this component only shows a state it is given, it decides nothing and the server still re-checks.
 * Updated 2026-11-20 (owner, polish): the bar sits IN the page flow inside a wrapper that reserves its own space (top margin, bottom
 * padding, an opaque page-colour backdrop), so the last section always ends above it and is never hidden; while scrolling it still
 * stays on screen. Long disabled-reasons wrap (`break-words`) instead of widening the bar.
 */
import { useId, type ReactNode } from 'react';
import { Button, type ButtonProps } from './Button';

/**
 * The sticky bar.
 * @param props `label` the accessible name of the group of actions, `children` the buttons, `note` an optional line shown at the left (for example the unsaved-changes hint).
 * @returns A group pinned to the bottom of the scrolling area, on a raised surface with a visible edge, inside a space-reserving wrapper.
 */
export function StickyActionBar({ label, children, note }: { label: string; children: ReactNode; note?: ReactNode }) {
  return (
    <div data-reserves-space="true" className="sticky bottom-0 z-10 -mx-1 mt-4 bg-bg pb-4 pt-2">
      <div role="group" aria-label={label} className="flex flex-wrap items-start gap-3 rounded-lg border border-control-border bg-surface px-4 py-2 shadow-md">
        {note && <div className="mr-auto min-w-40 self-center text-sm text-ink-soft">{note}</div>}
        <div className="ml-auto flex min-w-0 flex-wrap items-start gap-3">{children}</div>
      </div>
    </div>
  );
}

/** Props of {@link GuardedButton}. */
export interface GuardedButtonProps extends Omit<ButtonProps, 'aria-busy'> {
  /** True while the action runs: the button is disabled, shows a spinner and `busyLabel`. */
  busy?: boolean;
  /** The label while busy, for example "Saving...". Defaults to the normal label. */
  busyLabel?: ReactNode;
  /** Why the action is unavailable, in one short sentence. When set the button is disabled and the sentence is shown beside it. */
  disabledReason?: string | null;
}

/**
 * A button with real enabled, disabled-with-reason and busy states.
 * @param props See {@link GuardedButtonProps}; every other prop goes to the underlying Button.
 * @returns The button, and under it the reason sentence when there is one.
 * @remarks
 * Steps:
 * 1. Disable the button when it is busy, has a reason, or is disabled by the caller.
 * 2. When there is a reason, show it as visible text and point the button at it with `aria-describedby` (and a title), so it is available to the mouse, the keyboard and a screen reader.
 * 3. When busy, set `aria-busy`, show the spinner and the busy label.
 */
export function GuardedButton({ busy = false, busyLabel, disabledReason, children, disabled, ...rest }: GuardedButtonProps) {
  const reasonId = useId();
  const reason = disabledReason && !busy ? disabledReason : null;
  return (
    <span className="inline-flex max-w-56 flex-col items-start gap-1">
      <Button {...rest} disabled={busy || reason !== null || disabled} aria-busy={busy || undefined} aria-describedby={reason ? reasonId : rest['aria-describedby']} title={reason ?? rest.title}>
        {busy && <span aria-hidden="true" className="inline-block h-3.5 w-3.5 animate-spin rounded-full border-2 border-current border-t-transparent" />}
        {busy && busyLabel ? busyLabel : children}
      </Button>
      {reason && (
        <span id={reasonId} className="break-words text-xs text-ink-soft">
          {reason}
        </span>
      )}
    </span>
  );
}
