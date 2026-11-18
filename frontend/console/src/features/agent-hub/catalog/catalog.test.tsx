/**
 * File: catalog.test.tsx
 * Added 2026-11-15 (build-connector-operations-catalog). Tests of the shared catalog pieces: the chip filter bar (counts,
 * aria-pressed, toggle back to All), the truncated cell (title and focusable), the details drawer and button (accessible
 * name, focus trap, Escape, focus return, and Escape closing only the drawer when it sits in another dialog), and the
 * filter hook (URL mode keeps other parameters and replaces history; state mode leaves the URL alone).
 */
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { Dialog } from '@/shared/ui/Dialog';
import { ChipFilterBar } from './ChipFilterBar';
import { DetailsButton, DetailsDrawer } from './DetailsDrawer';
import { TruncatedText } from './TruncatedText';
import { useCatalogFilters } from './useCatalogFilters';

const OPTIONS = [
  { id: 'a', label: 'Alpha', count: 2 },
  { id: 'b', label: 'Beta', count: 1 },
];

describe('ChipFilterBar', () => {
  it('shows All with the total, then each option with its count, as toggle buttons', () => {
    render(<ChipFilterBar label="Filter" total={3} options={OPTIONS} value="all" onChange={() => {}} />);
    const group = screen.getByRole('group', { name: 'Filter' });
    expect(Array.from(group.querySelectorAll('button')).map((b) => b.textContent)).toEqual(['All3', 'Alpha2', 'Beta1']);
    expect(screen.getByRole('button', { name: /^All/ })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('button', { name: /^Alpha/ })).toHaveAttribute('aria-pressed', 'false');
  });

  it('reports the chosen id, and pressing the pressed chip again goes back to all', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const { rerender } = render(<ChipFilterBar label="Filter" total={3} options={OPTIONS} value="all" onChange={onChange} />);
    await user.click(screen.getByRole('button', { name: /^Beta/ }));
    expect(onChange).toHaveBeenLastCalledWith('b');
    rerender(<ChipFilterBar label="Filter" total={3} options={OPTIONS} value="b" onChange={onChange} />);
    expect(screen.getByRole('button', { name: /^Beta/ })).toHaveAttribute('aria-pressed', 'true');
    await user.click(screen.getByRole('button', { name: /^Beta/ }));
    expect(onChange).toHaveBeenLastCalledWith('all');
  });

  it('treats an unknown value as All, and is reachable and operable with the keyboard', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(<ChipFilterBar label="Filter" total={3} options={OPTIONS} value="zzz" onChange={onChange} />);
    expect(screen.getByRole('button', { name: /^All/ })).toHaveAttribute('aria-pressed', 'true');
    await user.tab();
    await user.tab();
    expect(screen.getByRole('button', { name: /^Alpha/ })).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(onChange).toHaveBeenCalledWith('a');
  });
});

describe('TruncatedText', () => {
  it('truncates, carries the full text as its title, and can take focus', async () => {
    const user = userEvent.setup();
    render(<TruncatedText text="A very long description of an operation" />);
    const cell = screen.getByText('A very long description of an operation');
    expect(cell).toHaveAttribute('title', 'A very long description of an operation');
    expect(cell).toHaveClass('truncate');
    await user.tab();
    expect(cell).toHaveFocus();
  });
});

/** Opens a drawer from a button, as a table row does. */
function DrawerHarness() {
  const [open, setOpen] = useState(false);
  return (
    <>
      <DetailsButton verb="Details" itemName="Widget" onOpen={() => setOpen(true)} />
      {open && (
        <DetailsDrawer title="Widget details" onClose={() => setOpen(false)}>
          <button type="button">Inside</button>
        </DetailsDrawer>
      )}
    </>
  );
}

describe('DetailsDrawer and DetailsButton', () => {
  it('names the button after the item, opens a labelled modal drawer, and returns focus on close', async () => {
    const user = userEvent.setup();
    render(<DrawerHarness />);
    const button = screen.getByRole('button', { name: 'Details for Widget' });
    expect(button).toHaveTextContent('Details');
    await user.click(button);
    const drawer = screen.getByRole('dialog', { name: 'Widget details' });
    expect(drawer).toHaveAttribute('aria-modal', 'true');
    await user.click(screen.getByRole('button', { name: 'Close' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(button).toHaveFocus();
  });

  it('traps Tab inside the drawer and closes on Escape with focus back on the button', async () => {
    const user = userEvent.setup();
    render(<DrawerHarness />);
    const button = screen.getByRole('button', { name: 'Details for Widget' });
    await user.click(button);
    const drawer = screen.getByRole('dialog', { name: 'Widget details' });
    for (let i = 0; i < 6; i += 1) {
      await user.tab();
      expect(drawer).toContainElement(document.activeElement as HTMLElement);
    }
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(button).toHaveFocus();
  });

  it('closes on a click outside the panel', async () => {
    const user = userEvent.setup();
    render(<DrawerHarness />);
    await user.click(screen.getByRole('button', { name: 'Details for Widget' }));
    await user.click(screen.getByRole('dialog').parentElement as HTMLElement);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('inside another dialog, Escape closes only the drawer', async () => {
    const user = userEvent.setup();
    const onOuterClose = vi.fn();
    render(
      <Dialog title="Outer" onClose={onOuterClose}>
        <DrawerHarness />
      </Dialog>,
    );
    await user.click(screen.getByRole('button', { name: 'Details for Widget' }));
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog', { name: 'Widget details' })).not.toBeInTheDocument();
    expect(onOuterClose).not.toHaveBeenCalled();
    await user.keyboard('{Escape}');
    expect(onOuterClose).toHaveBeenCalledTimes(1);
  });
});

/** Exercises the filter hook in either mode and prints the URL. */
function HookHarness({ inUrl }: { inUrl: boolean }) {
  const { values, set, clear } = useCatalogFilters(['cat', 'q'], inUrl);
  return (
    <>
      <div data-testid="values">{`${values.cat ?? ''}|${values.q ?? ''}`}</div>
      <div data-testid="url">{useLocation().search}</div>
      <button type="button" onClick={() => set('cat', 'x')}>
        set cat
      </button>
      <button type="button" onClick={() => set('q', 'hi')}>
        set q
      </button>
      <button type="button" onClick={() => set('cat', '')}>
        unset cat
      </button>
      <button type="button" onClick={clear}>
        clear
      </button>
    </>
  );
}

describe('useCatalogFilters', () => {
  it('in URL mode reads the URL, keeps other parameters, and clears only its own', async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={['/p?tab=node-types&cat=a']}>
        <HookHarness inUrl />
      </MemoryRouter>,
    );
    expect(screen.getByTestId('values')).toHaveTextContent('a|');
    await user.click(screen.getByRole('button', { name: 'set q' }));
    expect(screen.getByTestId('url')).toHaveTextContent('tab=node-types');
    expect(screen.getByTestId('url')).toHaveTextContent('q=hi');
    await user.click(screen.getByRole('button', { name: 'unset cat' }));
    expect(screen.getByTestId('url')).not.toHaveTextContent('cat=');
    await user.click(screen.getByRole('button', { name: 'clear' }));
    expect(screen.getByTestId('url')).toHaveTextContent('?tab=node-types');
    expect(screen.getByTestId('url')).not.toHaveTextContent('q=');
  });

  it('in state mode never touches the URL', async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={['/p?tab=x']}>
        <HookHarness inUrl={false} />
      </MemoryRouter>,
    );
    await user.click(screen.getByRole('button', { name: 'set cat' }));
    expect(screen.getByTestId('values')).toHaveTextContent('x|');
    expect(screen.getByTestId('url')).toHaveTextContent('?tab=x');
    expect(screen.getByTestId('url')).not.toHaveTextContent('cat=');
    await user.click(screen.getByRole('button', { name: 'clear' }));
    expect(screen.getByTestId('values')).toHaveTextContent('|');
  });
});
