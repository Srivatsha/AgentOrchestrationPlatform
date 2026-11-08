/**
 * File: PageHeader.test.tsx
 * Proves the shared PageHeader: one h1 title, optional subtitle and actions, and breadcrumbs that
 * link every crumb except the last, which is marked as the current page.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { PageHeader } from './PageHeader';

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
});
