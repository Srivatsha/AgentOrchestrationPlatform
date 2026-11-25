// File: CanvasTools.test.tsx
// Proves the "Show dots" toggle in the canvas tools: it reflects the current state (aria-pressed) and asks
// the page to flip it. The remembered choice itself is tested in the flow-canvas package (dots.test.tsx).

import { createRef } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { CanvasTools } from './CanvasTools';

/** Renders the tools with spies and the given dots state. */
function renderTools(showDots: boolean) {
  const onToggleDots = vi.fn();
  render(
    <CanvasTools
      nodes={[]}
      onFit={() => undefined}
      onTidy={() => undefined}
      tidyDisabled
      layoutSaveStatus="idle"
      onPickNode={() => undefined}
      searchInputRef={createRef<HTMLInputElement>()}
      showDots={showDots}
      onToggleDots={onToggleDots}
    />,
  );
  return onToggleDots;
}

describe('CanvasTools dots toggle', () => {
  it('shows the button pressed when dots are on and reports a click', () => {
    const onToggleDots = renderTools(true);
    const button = screen.getByRole('button', { name: 'Show dots' });
    expect(button).toHaveAttribute('aria-pressed', 'true');
    fireEvent.click(button);
    expect(onToggleDots).toHaveBeenCalledTimes(1);
  });

  it('shows the button not pressed when dots are off', () => {
    renderTools(false);
    expect(screen.getByRole('button', { name: 'Show dots' })).toHaveAttribute('aria-pressed', 'false');
  });
});
