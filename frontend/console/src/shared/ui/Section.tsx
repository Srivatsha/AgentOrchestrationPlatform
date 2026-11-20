/**
 * File: Section.tsx
 * Added 2026-11-20 (build-console-polish). The two building blocks that break a long editor into short parts:
 * `Section` is a white card with a header strip and a heading (a short part that is always open); `CollapsibleSection` is the same
 * card on a native `<details>`, closed unless asked otherwise, for the rare things (version history, where used, Advanced). Both are
 * a labelled `region` (the heading names it) and keyboard-operable with no script: the summary is a real disclosure widget. Colours
 * and depth come from the shared tokens (`card` surface, `section-head`, `control-border` focus), never a literal value.
 */
import { useId, type ReactNode } from 'react';

/**
 * A short always-open section.
 * @param props `title` the heading text, `description` an optional one-sentence purpose, `actions` optional controls at the right of the header, `children` the body, `headingLevel` 2 or 3 (default 3).
 * @returns A card with a header strip and the body, as a region named by its heading.
 */
export function Section({ title, description, actions, children, headingLevel = 3 }: { title: string; description?: ReactNode; actions?: ReactNode; children: ReactNode; headingLevel?: 2 | 3 }) {
  const id = useId();
  const Heading = headingLevel === 2 ? 'h2' : 'h3';
  return (
    <section aria-labelledby={id} className="overflow-hidden rounded-lg border border-line bg-surface shadow-sm">
      <header className="flex flex-wrap items-center justify-between gap-2 border-b border-line bg-section-head px-4 py-2.5">
        <div>
          <Heading id={id} className="section-title">
            {title}
          </Heading>
          {description && <p className="text-sm text-ink-soft">{description}</p>}
        </div>
        {actions}
      </header>
      <div className="flex flex-col gap-4 p-4">{children}</div>
    </section>
  );
}

/**
 * A section that is closed until opened.
 * @param props `title` the heading text, `summary` an optional short note shown beside the title when closed (for example "3 versions"), `defaultOpen` start open (default false), `children` the body, `label` an optional accessible name for the region (defaults to the title), `id` an optional element id so a link elsewhere on the page can open and scroll to it.
 * @returns A card whose header is a disclosure summary; the body is in the page (so it is findable) but hidden until opened.
 */
export function CollapsibleSection({ title, summary, defaultOpen = false, children, label, id }: { title: string; summary?: ReactNode; defaultOpen?: boolean; children: ReactNode; label?: string; id?: string }) {
  return (
    <section id={id} aria-label={label ?? title} className="overflow-hidden rounded-lg border border-line bg-surface shadow-sm">
      <details open={defaultOpen || undefined} className="group">
        <summary className="flex cursor-pointer select-none items-center justify-between gap-2 bg-section-head px-4 py-2.5 group-open:border-b group-open:border-line">
          <span className="section-title">{title}</span>
          <span className="flex items-center gap-2 text-sm text-ink-soft">
            {summary}
            <span aria-hidden="true" className="inline-block transition-transform group-open:rotate-90">
              ›
            </span>
          </span>
        </summary>
        <div className="flex flex-col gap-4 p-4">{children}</div>
      </details>
    </section>
  );
}
