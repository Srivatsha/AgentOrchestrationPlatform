/**
 * File: PageHeader.tsx
 * The title block at the top of every page: optional breadcrumbs, the page's one `<h1>`, an
 * optional subtitle, and right-aligned actions (usually buttons). One component so every page
 * has the same spacing, type scale and heading level.
 *
 * Updated 2026-11-25 (polish part 3 revision): the header is now ONE full-width white band attached to the top of the content area (no card, no radius,
 * no gap; border-bottom only) per the owner-approved mockup `.head`: negative margins cancel the main area's `p-6`; title and purpose on the left,
 * actions top right, and an optional `tabs` slot at the bottom edge (the underline Tabs variant sits on the band's rule).
 * A host page that owns tabs but whose tab panels render their own PageHeader (Runs, Projects > Shared) provides them through `PageHeaderTabsProvider`;
 * the nested header then draws them in its band. `embedded` (a header inside another page's tab, such as a project's Runs tab) draws a plain inline header with no band.
 * Updated 2026-11-20 (polish part 2b): the header sits on the white surface card (border and soft shadow) on every list page, with the title and
 * one-line purpose on the left and the primary action at the top right; data tables sit on the matching `.table-card` (index.css).
 * Updated 2026-11-08 (build-user-docs): an optional `help` guide section renders a small "?" link
 * beside the title that opens that section of the in-app guide (`/help/<section>`).
 */
import { createContext, useContext, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { IconChevronRight } from './icons';

/** Tabs offered by a host page to the PageHeader rendered inside its tab panel. */
const PageHeaderTabsContext = createContext<ReactNode>(null);

/** Provides `tabs` to the PageHeader rendered below it (see the file header). */
export const PageHeaderTabsProvider = PageHeaderTabsContext.Provider;

/** One breadcrumb. The last one is the current page and should have no `to`. */
export interface Crumb {
  /** Visible text. */
  label: string;
  /** Route to link to; omit for the current page. */
  to?: string;
}

/**
 * Renders a page header.
 * @param title The page title (rendered as the page's `<h1>`).
 * @param subtitle Optional one-line description under the title.
 * @param breadcrumbs Optional trail above the title; needs a Router (uses `Link`).
 * @param actions Optional right-side controls, e.g. a primary `Button` or a `Toolbar`.
 * @param help Optional guide location for this page's "?" link: a page slug such as `runs`, or `runs#cancel` for a section.
 * @param tabs Optional tab strip (a `<Tabs>` without children) rendered inside the band at its bottom edge.
 * @param embedded Render as a plain inline header (no band, no tabs) for a header inside another page's tab.
 * @param className Extra layout classes (margins).
 * @remarks
 * Steps:
 * 1. Render the breadcrumb `<nav>` only when crumbs are given; the last crumb gets `aria-current="page"`.
 * 2. When `help` is given, render a "?" link after the title; it needs a Router and has an accessible name.
 * 3. Render title and subtitle on the left and `actions` on the right, wrapping on narrow screens.
 */
export function PageHeader({
  title,
  subtitle,
  breadcrumbs,
  actions,
  help,
  tabs: tabsProp,
  embedded = false,
  className = '',
}: {
  title: ReactNode;
  subtitle?: ReactNode;
  breadcrumbs?: readonly Crumb[];
  actions?: ReactNode;
  help?: string;
  tabs?: ReactNode;
  embedded?: boolean;
  className?: string;
}) {
  const inherited = useContext(PageHeaderTabsContext);
  const tabs = embedded ? null : (tabsProp ?? inherited);
  const frame = embedded ? 'mb-4 pb-2' : `-mx-6 -mt-6 ${/(^| )mb-/.test(className) ? '' : 'mb-5'} border-b border-line bg-surface px-6 ${tabs ? 'pt-3.5' : 'py-3.5'} print:mx-0 print:mt-0`;
  return (
    <header className={`${frame} ${className}`}>
      {breadcrumbs && breadcrumbs.length > 0 && (
        <nav aria-label="Breadcrumb">
          <ol className="flex flex-wrap items-center gap-1 text-xs text-ink-soft">
            {breadcrumbs.map((crumb, i) => {
              const last = i === breadcrumbs.length - 1;
              return (
                <li key={`${i}-${crumb.label}`} className="flex items-center gap-1">
                  {crumb.to && !last ? (
                    <Link to={crumb.to} className="rounded-sm hover:text-ink hover:underline">
                      {crumb.label}
                    </Link>
                  ) : (
                    <span aria-current={last ? 'page' : undefined}>{crumb.label}</span>
                  )}
                  {!last && <IconChevronRight size={12} aria-hidden="true" />}
                </li>
              );
            })}
          </ol>
        </nav>
      )}
      <div className="mt-1 flex flex-wrap items-start justify-between gap-4">
        <div className="min-w-0">
          <div className="flex items-center gap-2">
            <h1 className="font-display text-xl font-semibold text-ink">{title}</h1>
            {help && (
              <Link
                to={`/help/${help}`}
                className="btn-ghost btn-sm btn-icon print:hidden"
                aria-label="Help for this page"
                title="Help for this page"
              >
                ?
              </Link>
            )}
          </div>
          {subtitle && <p className="mt-0.5 text-sm text-ink-soft">{subtitle}</p>}
        </div>
        {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
      </div>
      {tabs && <div className="mt-3.5 [&_.tab-list]:shadow-none">{tabs}</div>}
    </header>
  );
}
