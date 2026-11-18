/**
 * File: MarkdownView.test.tsx
 * Proves the guide's Markdown renderer is safe and wired to the app: raw HTML in Markdown is shown as
 * text and never becomes an element (no script, no image, no handler attribute), headings get the same
 * anchor ids the table of contents uses, and in-app links go through the router.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { MarkdownView } from './MarkdownView';

/** Renders Markdown inside a router (links need one). */
function renderMd(markdown: string) {
  return render(
    <MemoryRouter>
      <MarkdownView markdown={markdown} />
    </MemoryRouter>,
  );
}

describe('MarkdownView', () => {
  it('does not render raw HTML: tags stay inert text and no element or handler is created', () => {
    const { container } = renderMd(
      ['Plain <b id="raw-bold">bold</b> text.', '', '<script>window.__pwned = true</script>', '', '<img src="x" onerror="window.__pwned = true">', '', '<div class="x">block</div>'].join('\n'),
    );
    expect(container.querySelector('script')).toBeNull();
    expect(container.querySelector('img')).toBeNull();
    expect(container.querySelector('#raw-bold')).toBeNull();
    expect(container.querySelector('[onerror]')).toBeNull();
    expect(container.querySelector('div.x')).toBeNull();
    expect((window as unknown as { __pwned?: boolean }).__pwned).toBeUndefined();
  });

  it('shifts headings down one level and gives sections their anchor ids', () => {
    renderMd('# Page title\n\n## Cancel\n\n### Run again\n');
    expect(screen.getByRole('heading', { level: 2, name: 'Page title' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 3, name: 'Cancel' })).toHaveAttribute('id', 'cancel');
    expect(screen.getByRole('heading', { level: 4, name: 'Run again' })).toHaveAttribute('id', 'run-again');
  });

  it('keeps in-app links in the app and opens external links in a new tab', () => {
    renderMd('[Runs](/help/runs#cancel) and [Elsewhere](https://example.test/page)');
    expect(screen.getByRole('link', { name: 'Runs' })).toHaveAttribute('href', '/help/runs#cancel');
    expect(screen.getByRole('link', { name: 'Runs' })).not.toHaveAttribute('target');
    expect(screen.getByRole('link', { name: 'Elsewhere' })).toHaveAttribute('target', '_blank');
  });

  it('does not turn a javascript: link into a live link', () => {
    renderMd('[bad](javascript:alert(1))');
    const link = screen.queryByRole('link', { name: 'bad' });
    expect(link === null || !(link.getAttribute('href') ?? '').toLowerCase().startsWith('javascript:')).toBe(true);
  });
});
