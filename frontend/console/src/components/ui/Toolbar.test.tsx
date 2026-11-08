/**
 * File: Toolbar.test.tsx
 * Proves the shared Toolbar: the toolbar and group roles with their names, arrow/Home/End focus
 * movement across controls (wrapping, skipping disabled ones), and that text fields keep their own
 * arrow keys.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Toolbar, ToolbarGroup } from './Toolbar';

/** A toolbar with two groups, one disabled button and a text field. */
function Sample() {
  return (
    <Toolbar label="Run actions">
      <ToolbarGroup label="Primary">
        <button type="button">One</button>
        <button type="button" disabled>Skipped</button>
        <button type="button">Two</button>
      </ToolbarGroup>
      <ToolbarGroup>
        <input aria-label="Filter" defaultValue="abc" />
        <button type="button">Three</button>
      </ToolbarGroup>
    </Toolbar>
  );
}

describe('Toolbar', () => {
  it('exposes a named toolbar containing named groups', () => {
    render(<Sample />);
    expect(screen.getByRole('toolbar', { name: 'Run actions' })).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Primary' })).toBeInTheDocument();
  });

  it('moves focus with the arrow keys, wrapping and skipping disabled controls', async () => {
    const user = userEvent.setup();
    render(<Sample />);
    screen.getByRole('button', { name: 'One' }).focus();
    await user.keyboard('{ArrowRight}');
    expect(screen.getByRole('button', { name: 'Two' })).toHaveFocus();
    await user.keyboard('{End}');
    expect(screen.getByRole('button', { name: 'Three' })).toHaveFocus();
    await user.keyboard('{ArrowRight}');
    expect(screen.getByRole('button', { name: 'One' })).toHaveFocus();
    await user.keyboard('{ArrowLeft}');
    expect(screen.getByRole('button', { name: 'Three' })).toHaveFocus();
    await user.keyboard('{Home}');
    expect(screen.getByRole('button', { name: 'One' })).toHaveFocus();
  });

  it('leaves the arrow keys to a text field', async () => {
    const user = userEvent.setup();
    render(<Sample />);
    const field = screen.getByRole('textbox', { name: 'Filter' });
    field.focus();
    await user.keyboard('{ArrowRight}');
    expect(field).toHaveFocus();
  });
});
