/**
 * File: PageHeader.test.tsx
 * Proves the shared PageHeader: one h1 title, optional subtitle and actions, and breadcrumbs that
 * link every crumb except the last, which is marked as the current page.
 * Updated 2026-11-11 (build-user-docs): the optional `help` "?" link points into the guide, and is absent without it.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { PageHeader, PageHeaderTabsProvider } from './PageHeader';
import { Tabs } from './Tabs';

describe('PageHeader', () => {
  it('renders the title as the page heading with subtitle and actions', () => {
    render(
      <MemoryRouter>
        <PageHeader title="Runs" subtitle="All runs" actions={<button type="button">Start</button>} />
      </MemoryRouter>,
    );
    expect(screen.getByRole('heading', { level: 1, name: 'Runs' })).toBeInTheDocument();
    expect(screen.getByText('All runs')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Start' })).toBeInTheDocument();
    expect(screen.queryByRole('navigation', { name: 'Breadcrumb' })).not.toBeInTheDocument();
  });

  it('links the leading crumbs and marks the last as the current page', () => {
    render(
      <MemoryRouter>
        <PageHeader title="Detail" breadcrumbs={[{ label: 'Execution', to: '/runs' }, { label: 'Runs', to: '/runs' }, { label: 'Run 7' }]} />
      </MemoryRouter>,
    );
    const nav = screen.getByRole('navigation', { name: 'Breadcrumb' });
    expect(screen.getByRole('link', { name: 'Execution' })).toHaveAttribute('href', '/runs');
    expect(screen.queryByRole('link', { name: 'Run 7' })).not.toBeInTheDocument();
    expect(nav.querySelector('[aria-current="page"]')).toHaveTextContent('Run 7');
  });

  it('links a "Help for this page" "?" to the guide section when `help` is given', () => {
    render(
      <MemoryRouter>
        <PageHeader title="Runs" help="runs#cancel" />
      </MemoryRouter>,
    );
    expect(screen.getByRole('link', { name: 'Help for this page' })).toHaveAttribute('href', '/help/runs#cancel');
  });

  it('renders no help link without the `help` prop', () => {
    render(
      <MemoryRouter>
        <PageHeader title="Runs" />
      </MemoryRouter>,
    );
    expect(screen.queryByRole('link', { name: 'Help for this page' })).not.toBeInTheDocument();
  });

  it('is a full-width band (no card classes) with a tabs slot at its bottom edge and an actions slot', () => {
    render(
      <MemoryRouter>
        <PageHeader
          title="Agent Hub"
          subtitle="Purpose"
          actions={<button type="button">New agent</button>}
          tabs={<Tabs label="Hub sections" tabs={[{ id: 'a', label: 'Agents' }, { id: 'b', label: 'Tools' }]} />}
        />
      </MemoryRouter>,
    );
    const band = screen.getByRole('banner');
    expect(band.className).not.toMatch(/rounded|shadow|(^| )border( |$)/);
    expect(band.className).toContain('border-b');
    expect(band).toContainElement(screen.getByRole('tablist', { name: 'Hub sections' }));
    expect(band).toContainElement(screen.getByRole('button', { name: 'New agent' }));
  });

  it('draws tabs provided by a host page through the context, but not when embedded', () => {
    const tabs = <Tabs label="Host sections" tabs={[{ id: 'a', label: 'A' }]} />;
    render(
      <MemoryRouter>
        <PageHeaderTabsProvider value={tabs}>
          <PageHeader title="Runs" />
          <PageHeader title="Inner" embedded />
        </PageHeaderTabsProvider>
      </MemoryRouter>,
    );
    expect(screen.getAllByRole('tablist')).toHaveLength(1);
    const embedded = screen.getByRole('heading', { name: 'Inner' }).closest('header');
    expect(embedded?.className).not.toMatch(/-mx-6|bg-surface/);
  });
});
