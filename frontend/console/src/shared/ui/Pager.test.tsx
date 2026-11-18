/**
 * File: Pager.test.tsx
 * Proves the shared Pager and usePaging (build-console-pagination): the range text, the nav landmark and labelled
 * buttons, disabled ends, page-size changes, URL state (read, write, other parameters kept), clamping of an
 * out-of-range page, and the reset to page 1 when the reset key changes.
 */
import { useState } from 'react';
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { Pager, usePaging } from './Pager';

const ROWS = Array.from({ length: 60 }, (_, i) => `row-${i + 1}`);

/** A tiny list with a filter box, to drive the pager the way a page does. */
function Harness() {
  const [filter, setFilter] = useState('');
  const rows = ROWS.filter((r) => r.includes(filter));
  const paging = usePaging(rows.length, { resetKey: filter });
  return (
    <div>
      <input aria-label="filter" value={filter} onChange={(e) => setFilter(e.target.value)} />
      <ul>
        {paging.slice(rows).map((r) => (
          <li key={r}>{r}</li>
        ))}
      </ul>
      <Pager paging={paging} label="Rows pages" />
      <div data-testid="search">{useLocation().search}</div>
    </div>
  );
}

/** Renders the harness at a URL. */
function renderAt(url: string) {
  return render(
    <MemoryRouter initialEntries={[url]}>
      <Harness />
    </MemoryRouter>,
  );
}

describe('Pager', () => {
  it('shows the first 25 rows, the range text and a labelled nav landmark', () => {
    renderAt('/x');
    expect(screen.getByRole('navigation', { name: 'Rows pages' })).toBeInTheDocument();
    expect(screen.getByText('Showing 1-25 of 60')).toBeInTheDocument();
    expect(screen.getAllByRole('listitem')).toHaveLength(25);
    expect(screen.getByRole('button', { name: 'First page' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Previous page' })).toBeDisabled();
  });

  it('moves with next, last, previous and first, and writes page to the URL keeping other parameters', async () => {
    const user = userEvent.setup();
    renderAt('/x?tab=a');
    await user.click(screen.getByRole('button', { name: 'Next page' }));
    expect(screen.getByText('Showing 26-50 of 60')).toBeInTheDocument();
    expect(screen.getByTestId('search')).toHaveTextContent('tab=a');
    expect(screen.getByTestId('search')).toHaveTextContent('page=2');
    await user.click(screen.getByRole('button', { name: 'Last page' }));
    expect(screen.getByText('Showing 51-60 of 60')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Next page' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Previous page' }));
    expect(screen.getByText('Showing 26-50 of 60')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'First page' }));
    expect(screen.getByTestId('search')).not.toHaveTextContent('page=');
  });

  it('reads page and pageSize from the URL', () => {
    renderAt('/x?page=2&pageSize=50');
    expect(screen.getByText('Showing 51-60 of 60')).toBeInTheDocument();
  });

  it('clamps an out-of-range page and ignores an unknown page size', () => {
    renderAt('/x?page=99&pageSize=7');
    expect(screen.getByText('Showing 51-60 of 60')).toBeInTheDocument();
  });

  it('changing the page size returns to page 1', async () => {
    const user = userEvent.setup();
    renderAt('/x?page=2');
    await user.selectOptions(screen.getByLabelText('Rows per page'), '50');
    expect(screen.getByText('Showing 1-50 of 60')).toBeInTheDocument();
    expect(screen.getByTestId('search')).toHaveTextContent('pageSize=50');
    expect(screen.getByTestId('search')).not.toHaveTextContent('page=2');
  });

  it('returns to page 1 when the filter changes', async () => {
    const user = userEvent.setup();
    renderAt('/x?page=2');
    expect(screen.getByText('Showing 26-50 of 60')).toBeInTheDocument();
    await user.type(screen.getByLabelText('filter'), 'row-');
    expect(screen.getByText('Showing 1-25 of 60')).toBeInTheDocument();
    await user.type(screen.getByLabelText('filter'), '1');
    expect(screen.getByText(/Showing 1-\d+ of \d+/)).toBeInTheDocument();
  });

  it('renders nothing for an empty list', () => {
    function Empty() {
      const paging = usePaging(0);
      return <Pager paging={paging} label="Empty pages" />;
    }
    render(
      <MemoryRouter>
        <Empty />
      </MemoryRouter>,
    );
    expect(screen.queryByRole('navigation')).toBeNull();
  });
});
