/**
 * File: StickyActionBar.tsx
 * Added 2026-11-20 (build-console-polish). The bar that keeps an editor's main actions (Save draft, Publish, Approve) on screen
 * however long or short the page is, and `GuardedButton`, the button that goes in it. A guarded button has three real states,
 * not "faded": ENABLED, DISABLED with the reason written out beside it (and tied to the button with aria-describedby, so a
 * screen reader hears why), and BUSY (disabled, aria-busy, a spinner and a "Saving..." label). The permission and maker-checker
 * rules stay where they were: this component only shows a state it is given, it decides nothing and the server still re-checks.
 * Updated 2026-11-20 (owner, polish, revision 1): the bar is no longer sticky or floating. It RESERVES ITS OWN SPACE: it is an ordinary
 * flow child (`flex-none`, one row, h-12) that sits BELOW a scrolling body, so it is always on screen and can never cover content.
 *
 * LAYOUT CONTRACT (for every editor that uses the bar):
 * 1. The editor root is a flex column that fills the area it is given: `flex min-h-0 flex-1 flex-col gap-4`. The page that hosts it
 *    must hand it a bounded height (AgentHubPage does: AppShell's `<main>` is the scroller, the page root is `h-full` and the Tabs
 *    panel is a `min-h-0 flex-1` flex column while an agent is open).
 * 2. Everything that scrolls goes inside `<EditorBody>` (`min-h-0 flex-1 overflow-y-auto`).
 * 3. `<StickyActionBar>` is the LAST child of that root, outside `<EditorBody>`. Never put it inside the body, never add sticky, fixed or absolute.
 * If a host cannot give the editor a bounded height, the bar still never overlays: it simply sits in normal flow at the end of the page.
 * Updated 2026-11-20 (owner redesign): the agent editor no longer uses the bar (its actions live in the page header); the bar stays for other editors.
 * `GuardedButton` gained `reasonDisplay="hidden"`: the reason is still the title and the aria-describedby text, but visually hidden, for a header.
 * A disabled reason is one truncated line beside its button (full text in title and aria-describedby), so the bar stays one row.
 */
import { useId, type ReactNode } from 'react';
import { Button, type ButtonProps } from './Button';

/**
 * The scrolling body of an editor that has an action bar.
 * @param props `children` the sections, tabs and panels.
 * @returns A region that takes the remaining height and scrolls by itself, so the bar below it never moves.
 */
export function EditorBody({ children }: { children: ReactNode }) {
  return (
    <div data-editor-body="true" className="flex min-h-0 flex-1 flex-col gap-4 overflow-y-auto pb-1 pr-1">
      {children}
    </div>
  );
}

/**
 * The action bar: one compact row that reserves its own space.
 * @param props `label` the accessible name of the group of actions, `children` the buttons, `note` an optional line shown at the left (for example the unsaved-changes hint).
 * @returns A non-sticky, non-overlaying group, on a raised surface with a visible edge. See the layout contract in the file header.
 */
export function StickyActionBar({ label, children, note }: { label: string; children: ReactNode; note?: ReactNode }) {
  return (
    <div role="group" aria-label={label} data-reserves-space="true" className="flex h-12 flex-none items-center gap-3 rounded-lg border border-control-border bg-surface px-4 shadow-sm">
      {note && <div className="min-w-0 shrink truncate text-sm text-ink-soft">{note}</div>}
      <div className="ml-auto flex min-w-0 items-center gap-3">{children}</div>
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
  /** `inline` (default) shows the reason beside the button; `hidden` keeps it as the title and screen-reader description only. */
  reasonDisplay?: 'inline' | 'hidden';
}

/**
 * A button with real enabled, disabled-with-reason and busy states.
 * @param props See {@link GuardedButtonProps}; every other prop goes to the underlying Button.
 * @returns The button, and beside it the reason as one truncated line (full text in the title) when there is one.
 * @remarks
 * Steps:
 * 1. Disable the button when it is busy, has a reason, or is disabled by the caller.
 * 2. When there is a reason, show it as visible text and point the button at it with `aria-describedby` (and a title), so it is available to the mouse, the keyboard and a screen reader.
 * 2b. With `reasonDisplay="hidden"` the same text is visually hidden (sr-only) so a compact header has no stacked helper.
 * 3. When busy, set `aria-busy`, show the spinner and the busy label.
 */
export function GuardedButton({ busy = false, busyLabel, disabledReason, reasonDisplay = 'inline', children, disabled, ...rest }: GuardedButtonProps) {
  const reasonId = useId();
  const reason = disabledReason && !busy ? disabledReason : null;
  return (
    <span className="inline-flex min-w-0 items-center gap-2">
      <Button {...rest} className={`flex-none ${rest.className ?? ''}`} disabled={busy || reason !== null || disabled} aria-busy={busy || undefined} aria-describedby={reason ? reasonId : rest['aria-describedby']} title={reason ?? rest.title}>
        {busy && <span aria-hidden="true" className="inline-block h-3.5 w-3.5 animate-spin rounded-full border-2 border-current border-t-transparent" />}
        {busy && busyLabel ? busyLabel : children}
      </Button>
      {reason && (
        <span id={reasonId} title={reason} className={reasonDisplay === 'hidden' ? 'sr-only' : 'min-w-0 max-w-64 truncate text-xs text-ink-soft'}>
          {reason}
        </span>
      )}
    </span>
  );
}
