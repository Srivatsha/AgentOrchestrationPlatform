// File: Dialog.test.tsx
// Focus behaviour of the shared modal. Focus left on the page behind a dialog isn't only an
// accessibility gap: page shortcuts such as Delete act on whatever is selected back there.

import { fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it } from 'vitest';
import { Dialog } from './Dialog';

/** A trigger that opens a dialog, so focus has somewhere to return to. */
function Harness() {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" onClick={() => setOpen(true)}>
        Open
      </button>
      {open && (
        <Dialog title="Test" onClose={() => setOpen(false)}>
          <input aria-label="First" />
          <button type="button">Last</button>
        </Dialog>
      )}
    </>
  );
}

/** Opens the dialog the way a person does, with focus on the trigger. */
function openDialog() {
  render(<Harness />);
  const trigger = screen.getByText('Open');
  trigger.focus();
  fireEvent.click(trigger);
  return trigger;
}

describe('Dialog focus', () => {
  it('moves focus to the first control on open, not the Close button', () => {
    openDialog();
    expect(document.activeElement).toBe(screen.getByLabelText('First'));
  });

  it('wraps Tab at both ends, so focus cannot reach the page behind', () => {
    openDialog();
    const dialog = screen.getByRole('dialog');
    const close = screen.getByLabelText('Close');
    const last = screen.getByText('Last');

    last.focus();
    fireEvent.keyDown(dialog, { key: 'Tab' });
    expect(document.activeElement).toBe(close);

    fireEvent.keyDown(dialog, { key: 'Tab', shiftKey: true });
    expect(document.activeElement).toBe(last);
  });

  it('returns focus to what opened it', () => {
    const trigger = openDialog();
    fireEvent.keyDown(document, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(trigger);
  });
});
