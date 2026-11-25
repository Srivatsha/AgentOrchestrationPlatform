/**
 * File: StudioCanvasHeader.tsx
 * Added 2026-11-24 (build-console-polish part 3, step 2). The white header of the Studio canvas page, as in the approved mockup:
 * the breadcrumb "Workflow Studio / name" back to the list, the workflow name with its Draft chip, a quiet subtitle, the page
 * actions at the top right (passed in, so the handlers and permissions stay with the page), and the attached underline tabs
 * Canvas, Triggers, Versions and Comments. Presentational only: it holds no state and calls no API. Tokens only.
 */
import type { ReactNode } from 'react';
import { Breadcrumbs, StatusChip, Tabs, type TabDef } from '@/shared/ui';
import { IconEdit } from '@/shared/ui/icons';

/** The sections of the canvas page. */
export const STUDIO_TABS: readonly TabDef[] = [
  { id: 'canvas', label: 'Canvas' },
  { id: 'triggers', label: 'Triggers' },
  { id: 'versions', label: 'Versions' },
  { id: 'comments', label: 'Comments' },
];

/** A section id of the canvas page. */
export type StudioTab = 'canvas' | 'triggers' | 'versions' | 'comments';

/** Props of {@link StudioCanvasHeader}. */
export interface StudioCanvasHeaderProps {
  /** Where "Workflow Studio" in the breadcrumb goes (the list, keeping the project scope). */
  readonly listHref: string;
  /** The workflow's name, or a placeholder while it loads. */
  readonly name: string;
  /** One quiet line under the title (project and so on); omit for none. */
  readonly subtitle?: ReactNode;
  /** The header's action buttons and status text. */
  readonly actions: ReactNode;
  /** The selected section. */
  readonly tab: StudioTab;
  /** Called with the section the person picked. */
  readonly onTabChange: (tab: StudioTab) => void;
}

/**
 * Renders the header.
 * @param props See {@link StudioCanvasHeaderProps}.
 * @returns The `header` element with breadcrumb, title row and tabs.
 * @remarks
 * Steps:
 * 1. Breadcrumb: Workflow Studio (link to the list) then the workflow name as the current page.
 * 2. Title row: name and the Draft chip on the left; the actions group on the right.
 * 3. Underline tabs hang off the header's bottom rule.
 */
export function StudioCanvasHeader({ listHref, name, subtitle, actions, tab, onTabChange }: StudioCanvasHeaderProps) {
  return (
    <header className="flex-none border-b border-line bg-surface px-6 pt-3.5">
      <Breadcrumbs items={[{ label: 'Workflow Studio', to: listHref }]} current={name} />
      <div className="mt-2 flex flex-wrap items-start gap-x-4 gap-y-3">
        <div className="min-w-0">
          <div className="flex flex-wrap items-center gap-2.5">
            <h1 className="min-w-0 break-words font-display text-page-title font-bold text-ink">{name}</h1>
            <StatusChip label="Draft" tone="warning" icon={<IconEdit size={12} />} />
          </div>
          {subtitle && <p className="mt-0.5 truncate text-sm text-ink-soft">{subtitle}</p>}
        </div>
        <div role="group" aria-label="Workflow actions" className="ml-auto flex flex-wrap items-center gap-2">
          {actions}
        </div>
      </div>
      <Tabs variant="underline" label="Workflow sections" tabs={STUDIO_TABS} value={tab} onChange={(id) => onTabChange(id as StudioTab)} className="-mb-px mt-3 [&_.tab-list]:shadow-none" />
    </header>
  );
}
