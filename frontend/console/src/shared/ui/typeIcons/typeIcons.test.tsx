/**
 * File: typeIcons.test.tsx
 * Added 2026-11-19 (build-connection-wizard; control W22). `TypeIcons.areLocalAndDecorative`: every icon in the one
 * registry is local inline SVG with no URL in its source (nothing loads from the internet), is `aria-hidden` so the
 * product name must be read as text, draws with `currentColor` so it follows both themes, and an unknown or hostile key
 * draws the generic glyph and never becomes markup or a URL. Every key the server's type cards declare has an entry.
 */
import { render } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { TYPE_ICONS, TYPE_ICON_KEYS, TypeIcon } from './typeIcons';

/** The icon keys the server declares on its fixed cards (ConnectionTypeCatalog.FixedCards). */
const SERVER_KEYS = ['sql-server', 'postgresql', 'oracle', 'mongodb', 'amazon-s3', 'azure-blob', 'upload-file', 'rest-api', 'mcp', 'mail', 'mailbox', 'browser'];

describe('TypeIcons', () => {
  it('has an icon for every key the server declares', () => {
    for (const key of SERVER_KEYS) expect(TYPE_ICON_KEYS).toContain(key);
  });

  it('areLocalAndDecorative: inline SVG, no URL in any source, aria-hidden, currentColor', () => {
    for (const key of TYPE_ICON_KEYS) {
      const { container, unmount } = render(<TypeIcon iconKey={key} />);
      const html = container.innerHTML;
      expect(html, key).not.toMatch(/http/i);
      expect(html, key).not.toMatch(/<img|<image|xlink:href|href=|url\(/i);
      const svg = container.querySelector('svg');
      expect(svg, key).not.toBeNull();
      expect(svg).toHaveAttribute('aria-hidden', 'true');
      expect(svg).toHaveAttribute('stroke', 'currentColor');
      expect(container.firstElementChild).toHaveAttribute('aria-hidden', 'true');
      expect(container.querySelector('title, desc'), key).toBeNull();
      expect(container.textContent, key).toBe('');
      unmount();
    }
  });

  it('draws the generic glyph for an unknown or hostile key', () => {
    for (const key of ['https://evil.example/x.svg', '<svg onload=alert(1)>', 'constructor', '__proto__', '']) {
      const { container, unmount } = render(<TypeIcon iconKey={key} />);
      expect(container.firstElementChild).toHaveAttribute('data-type-icon', 'generic');
      expect(container.innerHTML).not.toMatch(/http|onload/i);
      unmount();
    }
  });

  it('keeps the registry free of duplicates of the same glyph for different database products', () => {
    const glyphs = new Set(Object.values(TYPE_ICONS));
    expect(glyphs.size).toBe(Object.keys(TYPE_ICONS).length);
  });
});
