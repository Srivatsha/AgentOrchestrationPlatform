/**
 * File: nodeTypeIcons.test.tsx
 * Proves every node type in the server catalog fixture has an icon (a new type without one fails here), that an unknown type
 * falls back to the neutral glyph, and that the icons are decorative.
 */
import { describe, expect, it } from 'vitest';
import { render } from '@testing-library/react';
import serverNodeTypes from '../../nodeTypes.server.json';
import { NODE_TYPE_ICONS, NodeTypeIcon } from './nodeTypeIcons';

const keys = (serverNodeTypes as unknown as { key: string }[]).map((t) => t.key);

describe('node type icons', () => {
  it('has an icon for every node type in the catalog', () => {
    expect(keys.length).toBeGreaterThan(10);
    expect(keys.filter((k) => !NODE_TYPE_ICONS[k])).toEqual([]);
  });

  it('has no entry for a type the catalog does not list', () => {
    expect(Object.keys(NODE_TYPE_ICONS).filter((k) => !keys.includes(k))).toEqual([]);
  });

  it('renders every icon, and a neutral fallback for an unknown type, as aria-hidden', () => {
    for (const key of [...keys, 'some.future.type']) {
      const { container, unmount } = render(<NodeTypeIcon typeId={key} />);
      expect(container.querySelector('svg')?.getAttribute('aria-hidden')).toBe('true');
      unmount();
    }
  });
});
