/**
 * File: DetailPageLayout.test.tsx
 * Tests of the shared detail-page layout: breadcrumb, header (title, chip, subtitle, actions), underline tabs attached to
 * the header, info line, the Details card facts, and the optional single-column body.
 */
import { render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { DetailPageLayout, DetailsCard } from './DetailPageLayout';

/** Renders a layout with every slot filled, optionally without the Details card. */
function setup(withDetails = true) {
  return render(
    <MemoryRouter>
      <DetailPageLayout
        crumbs={[
          { label: 'Hub', to: '/hub' },
          { label: 'Things', to: '/hub/things' },
        ]}
        current="Thing one"
        title="Thing one"
        chip={{ label: 'Published v1', tone: 'success' }}
        subtitle="A thing"
        actions={<button type="button">Do it</button>}
        actionsLabel="Thing actions"
        tabs={{ label: 'Thing sections', tabs: [{ id: 'a', label: 'A' }, { id: 'b', label: 'B' }], value: 'a', onChange: () => undefined }}
        infoLine="One quiet line"
        infoTestId="info"
        details={withDetails ? <DetailsCard facts={[{ label: 'ID', value: 'abc', mono: true, note: 'never changes' }, { label: 'Owner', value: 'Ana' }]} footer={<a href="#h">History</a>} /> : undefined}
      >
        <p>content</p>
      </DetailPageLayout>
    </MemoryRouter>,
  );
}

describe('DetailPageLayout', () => {
  it('shows the breadcrumb with links and the current page', () => {
    setup();
    const nav = screen.getByRole('navigation', { name: 'Breadcrumb' });
    expect(within(nav).getByRole('link', { name: 'Hub' })).toHaveAttribute('href', '/hub');
    expect(within(nav).getByRole('link', { name: 'Things' })).toHaveAttribute('href', '/hub/things');
    expect(nav.querySelector('[aria-current="page"]')).toHaveTextContent('Thing one');
  });

  it('puts title, chip, subtitle and actions in one header with the underline tabs inside it', () => {
    setup();
    const header = screen.getByRole('banner', { hidden: true }) ?? document.querySelector('header');
    expect(header).toBeTruthy();
    expect(screen.getByRole('heading', { level: 1, name: 'Thing one' })).toBeInTheDocument();
    expect(screen.getByTestId('status-chip')).toHaveAttribute('data-tone', 'success');
    expect(within(screen.getByRole('group', { name: 'Thing actions' })).getByRole('button', { name: 'Do it' })).toBeInTheDocument();
    const tablist = screen.getByRole('tablist', { name: 'Thing sections' });
    expect(tablist).toHaveAttribute('data-variant', 'underline');
    expect(document.querySelector('header')).toContainElement(tablist);
  });

  it('shows the info line and the Details card facts with a never-changes note', () => {
    setup();
    expect(screen.getByTestId('info')).toHaveTextContent('One quiet line');
    const card = screen.getByRole('complementary', { name: 'Details' });
    expect(within(card).getByText('ID')).toBeInTheDocument();
    expect(within(card).getByText('abc').tagName).toBe('CODE');
    expect(within(card).getByText('never changes')).toBeInTheDocument();
    expect(within(card).getByText('Ana')).toBeInTheDocument();
    expect(within(card).getByRole('link', { name: 'History' })).toBeInTheDocument();
  });

  it('renders a single column and no Details card when none is given', () => {
    setup(false);
    expect(screen.queryByRole('complementary', { name: 'Details' })).not.toBeInTheDocument();
    expect(screen.getByText('content')).toBeInTheDocument();
  });
});

describe('DetailsCard columns', () => {
  it('lays facts out in two columns, with a wide fact spanning both, when asked', () => {
    render(<DetailsCard columns={2} facts={[{ label: 'Run ID', value: 'r-1', mono: true, wide: true }, { label: 'Project', value: 'Claims' }]} />);
    const dl = screen.getByRole('complementary', { name: 'Details' }).querySelector('dl')!;
    expect(dl.className).toContain('grid-cols-2');
    expect(within(dl).getByText('Run ID').closest('div')!.className).toContain('col-span-2');
    expect(within(dl).getByText('Project').closest('div')!.className).not.toContain('col-span-2');
  });
});
