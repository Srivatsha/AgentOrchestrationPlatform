/**
 * File: Tabs.test.tsx
 * Proves the shared Tabs: ARIA roles and roving tabindex, arrow/Home/End keyboard movement that
 * wraps and skips disabled tabs, controlled and uncontrolled selection, panel wiring, and the
 * URL-held value (read, fallback for unknown values, write with other params kept).
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { Tabs } from './Tabs';

const TABS = [
  { id: 'a', label: 'Alpha' },
  { id: 'b', label: 'Beta' },
  { id: 'c', label: 'Gamma', disabled: true },
  { id: 'd', label: 'Delta' },
];

/** Shows the current URL search so tests can assert what Tabs wrote. */
function Search() {
  return <div data-testid="search">{useLocation().search}</div>;
}

describe('Tabs variants', () => {
  it('defaults to the underline variant and passes the page and section variants through as data-variant (the look lives in index.css)', () => {
    const { unmount } = render(<Tabs label="Page tabs" tabs={TABS} />);
    expect(screen.getByRole('tablist', { name: 'Page tabs' })).toHaveAttribute('data-variant', 'underline');
    unmount();
    const second = render(<Tabs label="Filled tabs" tabs={TABS} variant="page" />);
    expect(screen.getByRole('tablist', { name: 'Filled tabs' })).toHaveAttribute('data-variant', 'page');
    second.unmount();
    render(<Tabs label="Inner tabs" tabs={TABS} variant="section" />);
    expect(screen.getByRole('tablist', { name: 'Inner tabs' })).toHaveAttribute('data-variant', 'section');
  });
});

describe('Tabs', () => {
  it('renders a labelled tablist with the first tab selected and only it in the tab order', () => {
    render(<Tabs label="Sections" tabs={TABS} />);
    expect(screen.getByRole('tablist', { name: 'Sections' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Alpha' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tab', { name: 'Alpha' })).toHaveAttribute('tabindex', '0');
    expect(screen.getByRole('tab', { name: 'Beta' })).toHaveAttribute('tabindex', '-1');
  });

  it('moves with the arrow keys, wrapping and skipping disabled tabs, and Home/End jump to the ends', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(<Tabs label="Sections" tabs={TABS} onChange={onChange} />);
    screen.getByRole('tab', { name: 'Alpha' }).focus();

    await user.keyboard('{ArrowRight}');
    expect(screen.getByRole('tab', { name: 'Beta' })).toHaveFocus();
    expect(screen.getByRole('tab', { name: 'Beta' })).toHaveAttribute('aria-selected', 'true');

    await user.keyboard('{ArrowRight}');
    expect(screen.getByRole('tab', { name: 'Delta' })).toHaveFocus();

    await user.keyboard('{ArrowRight}');
    expect(screen.getByRole('tab', { name: 'Alpha' })).toHaveFocus();

    await user.keyboard('{ArrowLeft}');
    expect(screen.getByRole('tab', { name: 'Delta' })).toHaveFocus();

    await user.keyboard('{Home}');
    expect(screen.getByRole('tab', { name: 'Alpha' })).toHaveFocus();
    await user.keyboard('{End}');
    expect(screen.getByRole('tab', { name: 'Delta' })).toHaveFocus();
    expect(onChange).toHaveBeenLastCalledWith('d');
  });

  it('selects on click, and a controlled value is owned by the caller', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(<Tabs label="Sections" tabs={TABS} value="a" onChange={onChange} />);
    await user.click(screen.getByRole('tab', { name: 'Beta' }));
    expect(onChange).toHaveBeenCalledWith('b');
    expect(screen.getByRole('tab', { name: 'Alpha' })).toHaveAttribute('aria-selected', 'true');
  });

  it('renders the active panel labelled by its tab', async () => {
    const user = userEvent.setup();
    render(
      <Tabs label="Sections" tabs={TABS}>
        {(id) => <p>Panel {id}</p>}
      </Tabs>,
    );
    expect(screen.getByRole('tabpanel', { name: 'Alpha' })).toHaveTextContent('Panel a');
    await user.click(screen.getByRole('tab', { name: 'Beta' }));
    expect(screen.getByRole('tabpanel', { name: 'Beta' })).toHaveTextContent('Panel b');
  });

  it('holds the value in the URL: reads it and writes it keeping other params', async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={['/x?tab=b&env=prod']}>
        <Tabs label="Sections" tabs={TABS} urlParam="tab" />
        <Search />
      </MemoryRouter>,
    );
    expect(screen.getByRole('tab', { name: 'Beta' })).toHaveAttribute('aria-selected', 'true');

    await user.click(screen.getByRole('tab', { name: 'Delta' }));
    const search = new URLSearchParams(screen.getByTestId('search').textContent ?? '');
    expect(search.get('tab')).toBe('d');
    expect(search.get('env')).toBe('prod');
    expect(screen.getByRole('tab', { name: 'Delta' })).toHaveAttribute('aria-selected', 'true');
  });

  it.each(['nope', 'c'])('falls back to the first tab for the URL value %s without rewriting the URL', (value) => {
    render(
      <MemoryRouter initialEntries={[`/x?tab=${value}`]}>
        <Tabs label="Sections" tabs={TABS} urlParam="tab" />
        <Search />
      </MemoryRouter>,
    );
    expect(screen.getByRole('tab', { name: 'Alpha' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByTestId('search')).toHaveTextContent(`?tab=${value}`);
  });

  it('moves with the keyboard in URL mode too', async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={['/x']}>
        <Tabs label="Sections" tabs={TABS} urlParam="tab" />
        <Search />
      </MemoryRouter>,
    );
    screen.getByRole('tab', { name: 'Alpha' }).focus();
    await user.keyboard('{ArrowRight}');
    expect(screen.getByTestId('search')).toHaveTextContent('?tab=b');
    expect(screen.getByRole('tab', { name: 'Beta' })).toHaveFocus();
  });
});
