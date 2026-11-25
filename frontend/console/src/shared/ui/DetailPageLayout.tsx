/**
 * File: DetailPageLayout.tsx
 * The shared layout of every detail page (agent, tool, connection, ...): a breadcrumb, a white header (title, status chip,
 * one-line subtitle, actions at the top right, underline tabs hanging off the header's bottom rule), an optional notices
 * and info-line strip, and a body of one column or two (the content on the left, a `DetailsCard` 280px wide on the right,
 * stacking under the content on narrow screens). Every colour comes from a token (tint fills, tone ink, line, surface).
 *
 * Extracted 2026-11-20 (build-console-polish part 2a) from AgentEditor so the tool and connection pages match it exactly.
 * Updated 2026-11-20 (polish part 2a step 2): DetailsCard takes `columns={2}` (and a fact can be `wide`) so a page with a crowded body, the run
 * page, can hold the card inside a narrow pane instead of a third column.
 * Exports: Breadcrumbs, StatusChip, DetailsCard, DetailPageLayout.
 */
import { Link } from 'react-router-dom';
import { Fragment, type ReactNode } from 'react';
import { Tabs, type TabDef } from './Tabs';
import { IconChevronRight, IconInfo } from './icons';
import type { StatusLineTone } from './StatusLine';

/** One breadcrumb step: a link when `to` is given, plain text otherwise. */
export interface BreadcrumbItem {
  /** Visible text. */
  label: string;
  /** Link target; leave out for a step that is not clickable. */
  to?: string | { pathname?: string; search?: string };
  /** Optional decorative leading icon. */
  icon?: ReactNode;
}

/**
 * The breadcrumb above a title: links, then the current page as plain text with `aria-current="page"`.
 * @param props `items` are the linked steps; `current` is the page itself (omit while it is still loading).
 * @returns A `nav` labelled "Breadcrumb" holding an ordered list with chevron separators.
 */
export function Breadcrumbs({ items, current }: { items: readonly BreadcrumbItem[]; current?: string | null }) {
  const link = 'inline-flex items-center gap-1.5 rounded-sm hover:text-accent-text hover:underline';
  const sep = (key: string) => (
    <li key={key} aria-hidden="true">
      <IconChevronRight size={12} />
    </li>
  );
  return (
    <nav aria-label="Breadcrumb">
      <ol className="flex flex-wrap items-center gap-1.5 text-sm text-ink-soft">
        {items.map((it, i) => (
          <Fragment key={`${it.label}-${i}`}>
            {i > 0 && sep(`s${i}`)}
            <li>
              {it.to !== undefined ? (
                <Link to={it.to} className={link}>
                  {it.icon}
                  {it.label}
                </Link>
              ) : (
                <span className="inline-flex items-center gap-1.5">
                  {it.icon}
                  {it.label}
                </span>
              )}
            </li>
          </Fragment>
        ))}
        {current != null && (
          <>
            {sep('current-sep')}
            <li aria-current="page" className="font-medium text-ink">
              {current}
            </li>
          </>
        )}
      </ol>
    </nav>
  );
}

/** The chip's colours per tone, all from tokens (tint fill, tone ink). */
const CHIP_TONE: Record<StatusLineTone, string> = {
  neutral: 'bg-surface-2 text-ink-soft',
  info: 'bg-info-tint text-info',
  success: 'bg-success-tint text-success',
  warning: 'bg-warning-tint text-warning',
  danger: 'bg-danger-tint text-danger',
};

/**
 * The status chip beside a page title.
 * @param props The words and the tone (success, warning, info, danger, neutral).
 * @returns A rounded pill carrying `data-testid="status-chip"` and `data-tone`.
 */
export function StatusChip({ label, tone, icon }: { label: string; tone: StatusLineTone; icon?: ReactNode }) {
  return (
    <span data-testid="status-chip" data-tone={tone} className={`inline-flex items-center gap-1 rounded-full border border-transparent px-2.5 py-0.5 text-xs font-semibold ${CHIP_TONE[tone]}`}>
      {icon && <span aria-hidden="true">{icon}</span>}
      {label}
    </span>
  );
}

/** One row of the Details card. */
export interface DetailFact {
  /** The small label above the value. */
  label: string;
  /** The value; any node (a project link, a date). */
  value: ReactNode;
  /** Show the value as a small code box (an id). */
  mono?: boolean;
  /** A quiet note under the value (for example "never changes"). */
  note?: string;
  /** Span the whole row when the card has two columns (a long id). */
  wide?: boolean;
  /** Optional decorative line icon (sized 14) shown before the label; the label stays. */
  icon?: ReactNode;
}

/**
 * The Details card: a titled box of label/value rows and an optional footer (a link such as Version history).
 * @param props `facts` are the rows, `footer` an optional bottom strip, `columns` 1 (default) or 2 for a compact card.
 * @returns An `aside` labelled "Details".
 */
export function DetailsCard({ facts, footer, columns = 1 }: { facts: readonly DetailFact[]; footer?: ReactNode; columns?: 1 | 2 }) {
  return (
    <aside aria-label="Details" className="overflow-hidden rounded-lg border border-line bg-surface shadow-sm">
      <h2 className="section-title border-b border-line bg-section-head px-4 py-2.5">Details</h2>
      <dl className={`grid gap-3 p-4 text-sm ${columns === 2 ? 'grid-cols-2' : ''}`}>
        {facts.map((f) => (
          <div key={f.label} className={columns === 2 && f.wide ? 'col-span-2' : undefined}>
            <dt className="flex items-center gap-1 text-xs text-ink-muted">
              {f.icon && (
                <span aria-hidden="true" className="flex-none">
                  {f.icon}
                </span>
              )}
              {f.label}
            </dt>
            <dd className="mt-0.5">
              {f.mono ? (
                <code className="block w-fit max-w-full break-all rounded-sm border border-line bg-surface-2 px-1.5 py-0.5 font-mono text-[10.5px] tracking-tighter text-ink">{f.value}</code>
              ) : (
                <span className="font-medium">{f.value}</span>
              )}
              {f.note && <span className="block text-xs text-ink-muted">{f.note}</span>}
            </dd>
          </div>
        ))}
      </dl>
      {footer && <div className="border-t border-line px-4 py-3">{footer}</div>}
    </aside>
  );
}

/** Props of {@link DetailPageLayout}. */
export interface DetailPageLayoutProps {
  /** The linked breadcrumb steps. */
  crumbs: readonly BreadcrumbItem[];
  /** The page's own name, shown last in the breadcrumb. */
  current: string;
  /** The page title (usually the same as `current`). */
  title: string;
  /** The status chip words and tone; leave out for none. */
  chip?: { label: string; tone: StatusLineTone };
  /** One quiet line under the title. */
  subtitle?: ReactNode;
  /** Plain-text version of the subtitle for its hover title. */
  subtitleTitle?: string;
  /** The header's actions (buttons), shown top right. */
  actions?: ReactNode;
  /** Accessible name of the actions group, e.g. "Agent actions". */
  actionsLabel?: string;
  /** The underline section tabs, hanging off the header. Leave out for a page without sections. */
  tabs?: { label: string; tabs: readonly TabDef[]; value: string; onChange(id: string): void };
  /** Success, warning and failure notices shown above the info line; the strip hides itself while empty. */
  notices?: ReactNode;
  /** One quiet info line under the header. */
  infoLine?: ReactNode;
  /** `data-testid` of the info line. */
  infoTestId?: string;
  /** Content shown after the info line and across both columns (for example a problems list). */
  aboveBody?: ReactNode;
  /** The Details card for the right column; leave out for a single-column body. */
  details?: ReactNode;
  /** Content placed after the grid (dialogs). */
  overlays?: ReactNode;
  /** The page content (the left column). */
  children: ReactNode;
}

/**
 * Lays out a detail page.
 * @param props See {@link DetailPageLayoutProps}.
 * @returns The page: header with tabs, a notices strip, then the one- or two-column body.
 * @remarks
 * Steps:
 * 1. Cancel the shell's padding (`-m-6`) so the header runs edge to edge, then draw the white header with a bottom rule.
 * 2. Put the breadcrumb, then the title row (title and chip left, actions right), then the subtitle.
 * 3. Hang the underline tabs off the header (`-mb-px`) so the rule runs under them and the selected underline sits on it.
 * 4. Below, a grid: notices, info line and `aboveBody` span the full width; content is the left column; the Details card is the 17.5rem right column from `lg` up and stacks beneath on narrow screens.
 */
export function DetailPageLayout(props: DetailPageLayoutProps) {
  const { crumbs, current, title, chip, subtitle, subtitleTitle, actions, actionsLabel, tabs, notices, infoLine, infoTestId, aboveBody, details, overlays, children } = props;
  return (
    <div className="-m-6 flex min-h-full flex-col">
      <header className="border-b border-line bg-surface px-6 pt-3.5">
        <Breadcrumbs items={crumbs} current={current} />
        <div className="mt-2 flex flex-wrap items-start gap-x-4 gap-y-3">
          <div className="min-w-0">
            <div className="flex flex-wrap items-center gap-2.5">
              <h1 className="min-w-0 break-words font-display text-page-title font-bold text-ink">{title}</h1>
              {chip && <StatusChip label={chip.label} tone={chip.tone} />}
            </div>
            {subtitle && (
              <p className="mt-0.5 truncate text-sm text-ink-soft" title={subtitleTitle}>
                {subtitle}
              </p>
            )}
          </div>
          {actions && (
            <div role="group" aria-label={actionsLabel ?? 'Actions'} className="ml-auto flex flex-wrap items-center gap-2">
              {actions}
            </div>
          )}
        </div>
        {tabs && <Tabs variant="underline" label={tabs.label} tabs={tabs.tabs} value={tabs.value} onChange={tabs.onChange} className="-mb-px mt-3 [&_.tab-list]:shadow-none" />}
        {!tabs && <div className="pb-3" />}
      </header>

      <div className={`grid gap-5 p-6 ${details ? 'lg:grid-cols-[minmax(0,1fr)_17.5rem] lg:items-start' : ''}`}>
        <div className={`flex flex-col gap-3 empty:hidden ${details ? 'lg:col-span-2' : ''}`}>
          {notices}
          {infoLine && (
            <p role="status" data-testid={infoTestId} className="flex items-center gap-2 text-sm text-ink-soft">
              <span aria-hidden="true" className="flex-none text-info">
                <IconInfo size={16} />
              </span>
              <span>{infoLine}</span>
            </p>
          )}
          {aboveBody}
        </div>
        <div className="flex min-w-0 flex-col gap-4">{children}</div>
        {details}
      </div>
      {overlays}
    </div>
  );
}
