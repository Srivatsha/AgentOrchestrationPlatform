/**
 * File: MarkdownView.tsx
 * Added 2026-11-08 (build-user-docs). Renders one guide page's Markdown with `react-markdown`, the
 * only Markdown renderer in the Console. Raw HTML in the Markdown is NOT rendered: no `rehype-raw`,
 * no `dangerouslySetInnerHTML`, so an HTML tag in the content shows up as inert text. Every element is
 * styled with design-system tokens (Tailwind classes backed by `frontend/design-tokens`), headings get
 * anchor ids from `slugify` (the same function the table of contents uses), and links that start with
 * `/` or `#` stay inside the app.
 */
import { Children, isValidElement, type ComponentProps, type ReactNode } from 'react';
import ReactMarkdown, { type Components } from 'react-markdown';
import { Link } from 'react-router-dom';
import { slugify } from './slug';

/**
 * Flattens rendered heading children to plain text.
 * @param children What react-markdown passed to the heading.
 * @returns The concatenated text, so the anchor id matches the table of contents entry.
 */
function textOf(children: ReactNode): string {
  return Children.toArray(children)
    .map((child) => {
      if (typeof child === 'string' || typeof child === 'number') return String(child);
      if (isValidElement<{ children?: ReactNode }>(child)) return textOf(child.props.children);
      return '';
    })
    .join('');
}

/**
 * Element mapping: every Markdown element gets token-based classes; no raw colours or sizes. Heading levels
 * shift down one (Markdown `#` renders as `h2`) because the Help page's own title is the page's `h1`.
 */
const COMPONENTS: Components = {
  h1: ({ children }) => <h2 className="mb-3 font-display text-2xl font-semibold text-ink">{children}</h2>,
  h2: ({ children }) => (
    <h3 id={slugify(textOf(children))} className="mb-2 mt-8 scroll-mt-4 border-b border-line pb-1 font-display text-xl font-semibold text-ink">
      {children}
    </h3>
  ),
  h3: ({ children }) => (
    <h4 id={slugify(textOf(children))} className="mb-1 mt-5 scroll-mt-4 font-display text-lg font-semibold text-ink">
      {children}
    </h4>
  ),
  p: ({ children }) => <p className="my-3 text-base leading-relaxed text-ink">{children}</p>,
  ul: ({ children }) => <ul className="my-3 list-disc space-y-1 pl-6 text-base text-ink">{children}</ul>,
  ol: ({ children }) => <ol className="my-3 list-decimal space-y-1 pl-6 text-base text-ink">{children}</ol>,
  li: ({ children }) => <li className="leading-relaxed">{children}</li>,
  strong: ({ children }) => <strong className="font-semibold text-ink">{children}</strong>,
  blockquote: ({ children }) => <blockquote className="my-3 rounded-md border border-line bg-surface-2 px-4 py-1 text-ink-soft">{children}</blockquote>,
  hr: () => <hr className="my-6 border-line" />,
  pre: ({ children }) => <pre className="my-3 overflow-x-auto rounded-md border border-line bg-surface-2 p-3 font-mono text-sm text-ink">{children}</pre>,
  code: ({ children }) => <code className="rounded-sm bg-surface-2 px-1 py-0.5 font-mono text-sm text-ink">{children}</code>,
  a: ({ href, children }: ComponentProps<'a'>) => {
    const linkClass = 'rounded-sm text-accent underline hover:text-accent-hover';
    if (href && href.startsWith('/')) {
      return (
        <Link to={href} className={linkClass}>
          {children}
        </Link>
      );
    }
    if (href && href.startsWith('#')) {
      return (
        <a href={href} className={linkClass}>
          {children}
        </a>
      );
    }
    return (
      <a href={href} target="_blank" rel="noreferrer" className={linkClass}>
        {children}
      </a>
    );
  },
};

/**
 * Renders Markdown as guide content.
 * @param markdown The page source.
 * @remarks
 * Steps:
 * 1. Hand the source to `react-markdown` with the element mapping above and no plugins, so raw HTML stays text.
 * 2. Headings (Markdown level 2 and 3) get an `id` from `slugify` so `/help/<page>#<id>` can scroll to them.
 * 3. Links beginning with `/` use the router, `#` links stay on the page, anything else opens in a new tab.
 */
export function MarkdownView({ markdown }: { markdown: string }) {
  return <ReactMarkdown components={COMPONENTS}>{markdown}</ReactMarkdown>;
}
