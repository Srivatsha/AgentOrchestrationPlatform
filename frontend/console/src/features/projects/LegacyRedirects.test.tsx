/**
 * File: LegacyRedirects.test.tsx
 * Added 2026-11-15 (build-console-nav-consolidation). Proves the old `/queues` and `/assets` routes land on their new homes with the
 * project scope (and any other query parameters) kept, and that `queuesTabLink` builds the Queues-tab URLs the project and Shared
 * entries use.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { AssetsRedirect, QueuesRedirect } from './LegacyRedirects';
import { queuesTabLink } from './queueLinks';

/** Shows where the router ended up. */
function UrlProbe() {
  const { pathname, search } = useLocation();
  return <output data-testid="url">{`${pathname}${search}`}</output>;
}

/** Renders the two redirect routes at `url` and the probe on every route. */
function renderAt(url: string) {
  return render(
    <MemoryRouter initialEntries={[url]}>
      <Routes>
        <Route path="/queues" element={<QueuesRedirect />} />
        <Route path="/assets" element={<AssetsRedirect />} />
        <Route path="*" element={<UrlProbe />} />
      </Routes>
    </MemoryRouter>,
  );
}

describe('legacy redirects', () => {
  it('sends /queues to the Queues tab of Runs', () => {
    renderAt('/queues');
    expect(screen.getByTestId('url').textContent).toBe('/runs?tab=queues');
  });

  it('keeps the project scope and other parameters on /queues', () => {
    renderAt('/queues?projectId=p-1&shared=1');
    expect(screen.getByTestId('url').textContent).toBe('/runs?projectId=p-1&shared=1&tab=queues');
  });

  it('sends /assets with a project to that project\'s Assets tab', () => {
    renderAt('/assets?projectId=p%201');
    expect(screen.getByTestId('url').textContent).toBe('/projects/p%201?tab=assets');
  });

  it('sends /assets for "All projects" to the Shared entry', () => {
    renderAt('/assets');
    expect(screen.getByTestId('url').textContent).toBe('/projects/shared?tab=assets');
  });
});

describe('queuesTabLink', () => {
  it('builds the Queues-tab URL per scope', () => {
    expect(queuesTabLink()).toBe('/runs?tab=queues');
    expect(queuesTabLink('p-1')).toBe('/runs?tab=queues&projectId=p-1');
    expect(queuesTabLink('shared')).toBe('/runs?tab=queues&shared=1');
  });
});
