/**
 * File: Tabs.tsx
 * The shared accessible tab strip (WAI-ARIA tabs pattern): one `role="tablist"` with roving
 * tabindex, Left/Right arrows (wrapping), Home and End, and automatic activation. The selected tab
 * can be held by the caller (`value` + `onChange`), by the component (`defaultValue`), or in the
 * URL (`urlParam`), so a refresh or a shared link reopens the same tab. This is the only place
 * `role="tablist"` is written.
 *
 * Panels: pass `children` as a function of the active tab id and Tabs renders it inside a
 * `role="tabpanel"` labelled by the active tab; or leave `children` out and render your own content.
 *
 * Updated 2026-11-20 (build-console-polish): a `variant` prop (`page` filled brand segment in a tinted track, `section`
 * lighter raised pill); the look lives in the `.tab-list[data-variant]` rules in index.css, keyboard and ARIA unchanged.
 * Updated 2026-11-20 (owner redesign): an `underline` variant (attached to a bottom rule, brand underline on the selected tab), now the default.
 * Updated 2026-11-20 (polish, revision 1): a `panelClassName` prop so a host can make the panel a bounded flex column.
 * Updated 2026-11-08 (build-console-design-system review): onKeyDown and tabId have doc comments.
 * Updated 2026-11-29 (approval counts): an optional `countLabel` gives the count words for screen readers ("2 waiting"); the visible number is then hidden from them so the tab reads "Inbox, 2 waiting".
 */
import { useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import { useSearchParams } from 'react-router-dom';

/** One tab. */
export interface TabDef {
  /** Stable id; this is the value held in state or the URL. */
  id: string;
  /** Visible label. */
  label: string;
  /** Optional leading icon element (decorative). */
  icon?: ReactNode;
  /** Optional count or badge shown after the label. */
  count?: number | string;
  /** Words for the count, read after the label by screen readers (for example "2 waiting"). When set, the visible number is hidden from them. */
  countLabel?: string;
  /** Disabled tabs are skipped by the arrow keys and cannot be selected. */
  disabled?: boolean;
}

/** Props shared by every way of holding the selected tab. */
export interface TabsProps {
  /** Accessible name of the tab strip, e.g. "Release sections". Required. */
  label: string;
  /** The tabs, in order. */
  tabs: readonly TabDef[];
  /** Controlled selected id. When given, the caller owns the state and must update it in `onChange`. */
  value?: string;
  /** Initial selected id when uncontrolled; defaults to the first enabled tab. */
  defaultValue?: string;
  /** Called with the new id when the user selects a tab. */
  onChange?(id: string): void;
  /**
   * Hold the selected id in this URL search parameter (e.g. `"tab"`), replacing history entries so
   * Back does not step through tabs, and keeping every other parameter. A missing or unknown value
   * falls back to the first enabled tab without rewriting the URL. Needs a Router.
   */
  urlParam?: string;
  /** Optional panel renderer; see the file header. */
  children?: (activeId: string) => ReactNode;
  /** Extra layout classes for the wrapper. */
  className?: string;
  /** Extra layout classes for the tab panel (for example a bounded-height flex column for an editor with an action bar). */
  panelClassName?: string;
  /**
   * Look of the strip. `page` (default) is for tabs at the top of a page: a tinted track with the selected tab
   * as a filled brand segment. `section` is lighter, for switching inside a page or panel: a rule with a raised pill.
   * `underline` (the default since 2026-11-20) is the attached look: plain labels on a bottom rule, a brand underline on the selected tab.
   */
  variant?: 'page' | 'section' | 'underline';
}

/** The first tab that is not disabled, or undefined. */
function firstEnabled(tabs: readonly TabDef[]): string | undefined {
  return tabs.find((t) => !t.disabled)?.id;
}

/**
 * Renders tabs, holding the selection per the props.
 * @param props See {@link TabsProps}. With `urlParam` the selection lives in the URL; with `value`
 * the caller holds it; otherwise it is internal state.
 */
export function Tabs(props: TabsProps) {
  return props.urlParam ? <UrlTabs {...props} urlParam={props.urlParam} /> : <StateTabs {...props} />;
}

/** Uncontrolled, or controlled by the caller through `value`. */
function StateTabs(props: TabsProps) {
  const [internal, setInternal] = useState(props.defaultValue ?? firstEnabled(props.tabs) ?? '');
  const active = props.value ?? internal;
  return (
    <TabsView
      {...props}
      active={active}
      onSelect={(id) => {
        setInternal(id);
        props.onChange?.(id);
      }}
    />
  );
}

/**
 * Tabs whose selection is a URL search parameter.
 * @remarks
 * Steps:
 * 1. Read the parameter; accept it only if it names an enabled tab, else use the first enabled one.
 * 2. On select, set the parameter (keeping all others) with `replace: true`, then call `onChange`.
 */
function UrlTabs(props: TabsProps & { urlParam: string }) {
  const [params, setParams] = useSearchParams();
  const raw = params.get(props.urlParam);
  const active = props.tabs.some((t) => t.id === raw && !t.disabled) ? (raw as string) : (firstEnabled(props.tabs) ?? '');
  return (
    <TabsView
      {...props}
      active={active}
      onSelect={(id) => {
        const next = new URLSearchParams(params);
        next.set(props.urlParam, id);
        setParams(next, { replace: true });
        props.onChange?.(id);
      }}
    />
  );
}

/**
 * The markup and keyboard behaviour, independent of where the selection is held.
 * @remarks
 * Steps (keyboard):
 * 1. Left/Right move to the previous/next enabled tab, wrapping; Home/End jump to the first/last.
 * 2. Select it (automatic activation) and move focus to it.
 * 3. Only the active tab is in the Tab order (roving tabindex); Tab moves on into the panel.
 */
function TabsView({
  label,
  tabs,
  active,
  onSelect,
  children,
  className = '',
  panelClassName = 'pt-4',
  variant = 'underline',
}: TabsProps & { active: string; onSelect(id: string): void }) {
  const base = useId();
  const listRef = useRef<HTMLDivElement>(null);
  /** The DOM id of the tab button for a tab id, unique per Tabs instance. */
  const tabId = (id: string) => `${base}-tab-${id}`;
  const panelId = `${base}-panel`;

  /**
   * Roving-focus keys for the tab strip (WAI-ARIA tabs, automatic activation).
   * @param e The key event bubbling from a tab button.
   * @remarks
   * Steps:
   * 1. Find the active tab among the enabled ones; do nothing if there is none.
   * 2. ArrowRight/ArrowLeft pick the next/previous enabled tab, wrapping; Home/End pick the first/last.
   * 3. For any other key, leave the event alone so Tab and typing behave normally.
   * 4. Otherwise prevent the default scroll, select the tab and move focus to its button.
   */
  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    const enabled = tabs.filter((t) => !t.disabled);
    const index = enabled.findIndex((t) => t.id === active);
    if (enabled.length === 0 || index < 0) return;
    let next: TabDef | undefined;
    if (e.key === 'ArrowRight') next = enabled[(index + 1) % enabled.length];
    else if (e.key === 'ArrowLeft') next = enabled[(index - 1 + enabled.length) % enabled.length];
    else if (e.key === 'Home') next = enabled[0];
    else if (e.key === 'End') next = enabled[enabled.length - 1];
    if (!next) return;
    e.preventDefault();
    onSelect(next.id);
    listRef.current?.querySelector<HTMLElement>(`[id="${tabId(next.id)}"]`)?.focus();
  }

  return (
    <div className={className}>
      <div ref={listRef} role="tablist" aria-label={label} className="tab-list" data-variant={variant} onKeyDown={onKeyDown}>
        {tabs.map((t) => {
          const selected = t.id === active;
          return (
            <button
              key={t.id}
              id={tabId(t.id)}
              type="button"
              role="tab"
              aria-selected={selected}
              aria-controls={children ? panelId : undefined}
              tabIndex={selected ? 0 : -1}
              disabled={t.disabled}
              className="tab disabled:pointer-events-none disabled:opacity-50"
              onClick={() => onSelect(t.id)}
            >
              {t.icon && <span aria-hidden="true">{t.icon}</span>}
              {t.label}
              {t.count !== undefined && (
                <span className="rounded-full bg-surface-2 px-1.5 text-xs text-ink-soft" aria-hidden={t.countLabel ? true : undefined} data-testid={`tab-count-${t.id}`}>
                  {t.count}
                </span>
              )}
              {t.count !== undefined && t.countLabel && <span className="sr-only">{`, ${t.countLabel}`}</span>}
            </button>
          );
        })}
      </div>
      {children && (
        <div id={panelId} role="tabpanel" aria-labelledby={tabId(active)} tabIndex={0} className={panelClassName}>
          {children(active)}
        </div>
      )}
    </div>
  );
}
