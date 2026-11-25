/**
 * File: StudioCanvasHeader.tsx
 * Added 2026-11-24 (build-console-polish part 3, step 2). The white header of the Studio canvas page.
 * Reworked 2026-11-25 (build-canvas-connectors, pass C): ONE row, left to right: the breadcrumb "Workflow Studio ›", the workflow name,
 * the Draft chip, an info button (the project and the "Triggers are set in Environments" link moved into its popover), the attached
 * underline tabs Canvas, Versions and Comments, then the page actions (passed in, so handlers and permissions stay with the page) on the right.
 * Presentational only: the only state is whether the info popover is open; it calls no API. Tokens only.
 */
import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { StatusChip, Tabs, type TabDef } from '@/shared/ui';
import { IconEdit, IconInfo } from '@/shared/ui/icons';

/** The sections of the canvas page. */
export const STUDIO_TABS: readonly TabDef[] = [
  { id: 'canvas', label: 'Canvas' },
  { id: 'versions', label: 'Versions' },
  { id: 'comments', label: 'Comments' },
];

/** A section id of the canvas page. */
export type StudioTab = 'canvas' | 'versions' | 'comments';

/** Props of {@link StudioCanvasHeader}. */
export interface StudioCanvasHeaderProps {
  /** Where "Workflow Studio" in the breadcrumb goes (the list, keeping the project scope). */
  readonly listHref: string;
  /** The workflow's name, or a placeholder while it loads. */
  readonly name: string;
  /** The workflow's project name, shown in the info popover as "Project <name>"; omit when unknown. */
  readonly projectName?: string;
  /** The header's action buttons and status text. */
  readonly actions: ReactNode;
  /** Where this workflow's triggers are managed (its release page, Triggers tab); omit to hide the link. */
  readonly triggersHref?: string;
  /** The selected section. */
  readonly tab: StudioTab;
  /** Called with the section the person picked. */
  readonly onTabChange: (tab: StudioTab) => void;
}

/**
 * The info button and its popover.
 * @param props The project name and the triggers link target.
 * @returns A button that toggles (and on hover or focus shows) a small panel with "Project <name>" and the triggers link.
 * @remarks
 * Steps:
 * 1. Click toggles the panel; hovering or focusing the wrapper also opens it, leaving closes it.
 * 2. Esc closes it and marks the event handled, so the focus-mode Esc handler leaves it alone.
 * 3. A press outside closes it.
 */
function InfoPopover({ projectName, triggersHref }: { projectName?: string; triggersHref?: string }) {
  const [open, setOpen] = useState(false);
  const wrapRef = useRef<HTMLSpanElement>(null);
  const panelId = useId();

  useEffect(() => {
    if (!open) return;
    /** Closes the popover on a press outside it. */
    const onDown = (e: MouseEvent) => {
      if (!wrapRef.current?.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener('mousedown', onDown);
    return () => document.removeEventListener('mousedown', onDown);
  }, [open]);

  return (
    <span
      ref={wrapRef}
      className="relative inline-flex"
      onMouseEnter={() => setOpen(true)}
      onMouseLeave={() => setOpen(false)}
      onKeyDown={(e) => {
        if (e.key === 'Escape' && open) {
          e.preventDefault();
          setOpen(false);
        }
      }}
    >
      <button
        type="button"
        aria-label="About this workflow"
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        title="Project and triggers"
        onClick={() => setOpen((v) => !v)}
        data-testid="studio-info-button"
        className="flex h-7 w-7 items-center justify-center rounded-sm text-ink-muted hover:bg-surface-2 hover:text-ink focus-visible:outline focus-visible:outline-2 focus-visible:outline-accent"
      >
        <IconInfo size={16} />
      </button>
      {open && (
        <div id={panelId} role="group" aria-label="Workflow details" className="absolute left-0 top-full z-30 w-64 rounded-md border border-line bg-surface-raised p-3 text-sm shadow-lg">
          {projectName && <p className="text-ink-soft">Project {projectName}</p>}
          {triggersHref ? (
            <p className={projectName ? 'mt-1' : ''}>
              <Link to={triggersHref} data-testid="triggers-in-environments" className="text-accent hover:underline focus-visible:underline">
                Triggers are set in Environments
              </Link>
            </p>
          ) : (
            <p className="text-ink-soft">Triggers are set in Environments</p>
          )}
        </div>
      )}
    </span>
  );
}

/**
 * Renders the header.
 * @param props See {@link StudioCanvasHeaderProps}.
 * @returns The `header` element holding the single row.
 * @remarks
 * Steps:
 * 1. Breadcrumb link "Workflow Studio" then a chevron, the name as the page heading, the Draft chip and the info button.
 * 2. The underline tabs follow inline, hanging off the header's bottom rule.
 * 3. The actions group sits at the right end; the row wraps on a narrow window rather than clipping.
 */
export function StudioCanvasHeader({ listHref, name, projectName, triggersHref, actions, tab, onTabChange }: StudioCanvasHeaderProps) {
  return (
    <header className="flex-none border-b border-line bg-surface px-6">
      <div className="flex flex-wrap items-center gap-x-3 gap-y-1 pt-2">
        <nav aria-label="Breadcrumb" className="flex-none text-sm">
          <Link to={listHref} className="text-ink-soft hover:text-ink hover:underline focus-visible:underline">
            Workflow Studio
          </Link>
          <span aria-hidden="true" className="ml-1.5 text-ink-muted">
            ›
          </span>
        </nav>
        <h1 className="min-w-0 truncate font-display text-page-title font-bold text-ink" title={name}>
          {name}
        </h1>
        <StatusChip label="Draft" tone="warning" icon={<IconEdit size={12} />} />
        <InfoPopover projectName={projectName} triggersHref={triggersHref} />
        <Tabs variant="underline" label="Workflow sections" tabs={STUDIO_TABS} value={tab} onChange={(id) => onTabChange(id as StudioTab)} className="-mb-px ml-2 self-end [&_.tab-list]:shadow-none" />
        <div role="group" aria-label="Workflow actions" className="ml-auto flex flex-wrap items-center gap-2 pb-2">
          {actions}
        </div>
      </div>
    </header>
  );
}
