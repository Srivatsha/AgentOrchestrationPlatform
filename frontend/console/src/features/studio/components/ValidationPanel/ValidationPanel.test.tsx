// File: ValidationPanel.test.tsx
// Proves each issue row offers "Fix with AI", that it sends a prefilled message describing the
// issue to the chat panel (via the prompt bus), and that it does not also trigger the row's
// select-on-canvas click.

import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { subscribeAiPrompts } from '../../domain/aiEditing/aiPromptBus';
import { ValidationPanel } from './ValidationPanel';

const issue = { severity: 'blocking' as const, code: 'CYCLE_NO_EXIT', message: 'Loop has no exit.', nodeId: 'n1' };

describe('ValidationPanel Fix with AI', () => {
  it('publishes a prompt describing the issue, without selecting the node', async () => {
    const received: string[] = [];
    const unsubscribe = subscribeAiPrompts((p) => received.push(p));
    const onIssueClick = vi.fn();
    render(<ValidationPanel issues={[issue]} onIssueClick={onIssueClick} />);

    await userEvent.click(screen.getByRole('button', { name: 'Fix CYCLE_NO_EXIT with AI' }));
    unsubscribe();

    expect(received).toHaveLength(1);
    expect(received[0]).toContain('CYCLE_NO_EXIT');
    expect(received[0]).toContain('Node: n1');
    expect(onIssueClick).not.toHaveBeenCalled();
  });

  it('uses a custom handler when supplied, for warnings too', async () => {
    const onFix = vi.fn();
    render(<ValidationPanel issues={[{ severity: 'warning', code: 'W1', message: 'm' }]} onFixWithAi={onFix} />);
    await userEvent.click(screen.getByTestId('validation-fix-W1'));
    expect(onFix).toHaveBeenCalledWith(expect.objectContaining({ code: 'W1' }));
  });
});
