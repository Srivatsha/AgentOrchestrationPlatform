/**
 * File: HelpPage.tsx
 * Added 2026-11-08 (build-user-docs). The in-app user guide at `/help` and `/help/:slug`. A left table
 * of contents follows the Console nav groups (the open page also lists its own sections), a search box
 * filters page titles and headings, a deep link such as `/help/runs#cancel` scrolls to that section,
 * and print styles drop the navigation so a page prints as plain text. Open to any signed-in user: the
 * route has no permission gate, because help describes the product and exposes no tenant data.
 * The content is Markdown in `src/help/content/`, listed in `help/guide.ts`.
 */
import { useEffect, useState } from 'react';
import { Link, useLocation, useParams } from 'react-router-dom';
import { EmptyState, PageHeader } from '../components/ui';
import { findGuidePage, guideGroups, helpPath, searchGuide } from '../help/guide';
import { MarkdownView } from '../help/MarkdownView';

/** Class for a table of contents link; the open page is marked with the accent tint. */
function tocLinkClass(active: boolean): string {
  return `block truncate rounded-md px-3 py-1.5 text-sm font-medium ${
    active ? 'bg-accent-tint text-accent' : 'text-ink-soft hover:bg-surface-2 hover:text-ink'
  }`;
}

/**
 * The help page.
 * @remarks
 * Steps:
 * 1. Resolve the page from the `:slug` URL segment (the default page when absent). An unknown slug shows an empty state with a link back to the guide.
 * 2. Render the table of contents: groups in nav order, the open page marked `aria-current="page"` with its sections listed beneath it.
 * 3. While the search box has text, replace the table of contents with title and heading matches.
 * 4. After each page or hash change, scroll to the element whose id equals the hash, or to the top when there is no hash.
 * 5. Render the page's Markdown with `MarkdownView`.
 */
export function HelpPage() {
  const { slug } = useParams<{ slug: string }>();
  const { hash } = useLocation();
  const [query, setQuery] = useState('');
  const page = findGuidePage(slug);
  const hits = searchGuide(query);
  const searching = query.trim() !== '';

  useEffect(() => {
    const id = decodeURIComponent(hash.replace(/^#/, ''));
    const target = id ? document.getElementById(id) : null;
    if (target && typeof target.scrollIntoView === 'function') {
      target.scrollIntoView();
    } else if (typeof document.getElementById('main-content')?.scrollTo === 'function') {
      document.getElementById('main-content')?.scrollTo({ top: 0 });
    }
  }, [slug, hash, page]);

  return (
    <div className="flex flex-col gap-4">
      <PageHeader title="Help" subtitle="How to use the Console, one page per area." className="mb-0 print:hidden" />

      <div className="flex flex-col gap-6 md:flex-row md:items-start">
        <aside className="flex w-full flex-none flex-col gap-3 print:hidden md:sticky md:top-0 md:w-64">
          <div>
            <label htmlFor="help-search" className="field-label">
              Search the guide
            </label>
            <input
              id="help-search"
              type="search"
              className="field-input"
              placeholder="Titles and headings"
              value={query}
              onChange={(e) => setQuery(e.target.value)}
            />
          </div>

          {searching ? (
            <nav aria-label="Search results">
              {hits.length === 0 ? (
                <p className="px-1 text-sm text-ink-soft" role="status">
                  No titles or headings match &ldquo;{query.trim()}&rdquo;.
                </p>
              ) : (
                <ul className="flex flex-col gap-0.5">
                  {hits.map((hit) => (
                    <li key={hit.to}>
                      <Link to={hit.to} onClick={() => setQuery('')} className={tocLinkClass(false)}>
                        {hit.heading ? hit.heading.text : hit.page.title}
                        <span className="block truncate text-xs font-normal text-ink-muted">{hit.heading ? hit.page.title : hit.page.group}</span>
                      </Link>
                    </li>
                  ))}
                </ul>
              )}
            </nav>
          ) : (
            <nav aria-label="Help contents" className="flex flex-col gap-2">
              {guideGroups().map((group) => (
                <div key={group.label}>
                  <div className="px-3 pb-1 pt-2 text-[11px] font-semibold uppercase tracking-wider text-ink-muted">{group.label}</div>
                  <ul className="flex flex-col gap-0.5">
                    {group.pages.map((p) => {
                      const active = page?.slug === p.slug;
                      return (
                        <li key={p.slug}>
                          <Link to={helpPath(p.slug)} aria-current={active ? 'page' : undefined} className={tocLinkClass(active)}>
                            {p.title}
                          </Link>
                          {active && p.headings.length > 0 && (
                            <ul className="ml-3 mt-0.5 flex flex-col border-l border-line">
                              {p.headings.filter((h) => h.level === 2).map((h) => (
                                <li key={h.id}>
                                  <Link to={helpPath(p.slug, h.id)} className="block truncate rounded-sm px-3 py-1 text-xs text-ink-soft hover:text-ink hover:underline">
                                    {h.text}
                                  </Link>
                                </li>
                              ))}
                            </ul>
                          )}
                        </li>
                      );
                    })}
                  </ul>
                </div>
              ))}
            </nav>
          )}
        </aside>

        <article className="min-w-0 max-w-3xl flex-1" aria-label={page?.title ?? 'Help'}>
          {page ? (
            <MarkdownView markdown={page.markdown} />
          ) : (
            <EmptyState
              title="That help page does not exist"
              description="The link may be out of date. Pick a page from the contents."
              action={
                <Link to={helpPath('getting-started')} className="btn-secondary">
                  Go to Getting started
                </Link>
              }
            />
          )}
        </article>
      </div>
    </div>
  );
}
