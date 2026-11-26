/**
 * File: JsonView.test.tsx
 * Tests of the upgraded shared JSON viewer (build-run-readability): decoding of strings that hold JSON (nested, bounded,
 * invalid left alone), "Show as stored", array folding and expansion, Copy of the as-stored text, search count and
 * the masked placeholder style.
 */
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { JsonView } from './JsonView';
import { formatJsonForView, MAX_DECODE_DEPTH } from './code/formatJsonForView';

/** Text of the code area. */
function codeText(): string {
  return screen.getByTestId('v').textContent ?? '';
}

describe('JsonView decoding', () => {
  it('shows a string that holds JSON as nested formatted JSON with a decoded chip', () => {
    const value = JSON.stringify({ args: JSON.stringify({ url: 'https://x', n: 1 }) });
    render(<JsonView value={value} label="V" testId="v" />);
    expect(codeText()).toContain('"url": "https://x"');
    expect(codeText()).not.toContain('\\"url\\"');
    expect(document.querySelector('[data-token="decoded"]')).not.toBeNull();
    expect(screen.getByTestId('v-decoded-note')).toHaveTextContent('1 value decoded from text');
  });

  it('decodes recursively, up to the depth limit', () => {
    let inner: unknown = { leaf: true };
    for (let i = 0; i < MAX_DECODE_DEPTH + 2; i++) inner = { next: JSON.stringify(inner) };
    const out = formatJsonForView(JSON.stringify(inner), { decode: true, arrayLimit: 20, expanded: new Set() });
    expect(out.decodedCount).toBe(MAX_DECODE_DEPTH);
    expect(out.text).toContain('\\"next\\"');
  });

  it('leaves a string that is not valid JSON as text', () => {
    const out = formatJsonForView(JSON.stringify({ a: '{not json', b: '[1,2' }), { decode: true, arrayLimit: 20, expanded: new Set() });
    expect(out.decodedCount).toBe(0);
    expect(out.text).toContain('"{not json"');
  });

  it('Show as stored returns the exact original text and Show decoded goes back', () => {
    const value = JSON.stringify({ args: JSON.stringify({ k: 1 }) });
    render(<JsonView value={value} label="V" testId="v" />);
    fireEvent.click(screen.getByRole('button', { name: 'Show as stored' }));
    expect(codeText()).toContain('"args": "{\\"k\\":1}"');
    expect(document.querySelector('[data-token="decoded"]')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Show decoded' }));
    expect(document.querySelector('[data-token="decoded"]')).not.toBeNull();
  });

  it('keeps old behaviour for plain JSON and invalid text', () => {
    const { unmount } = render(<JsonView value='{"a":1}' label="V" testId="v" />);
    expect(codeText()).toContain('"a": 1');
    expect(screen.queryByTestId('v-decoded-note')).toBeNull();
    unmount();
    render(<JsonView value="{oops" label="V" testId="v" />);
    expect(screen.getByTestId('v-invalid')).toBeInTheDocument();
  });
});

describe('JsonView folding, copy, search and masks', () => {
  it('folds a long array to 20 items and expands on click', () => {
    render(<JsonView value={JSON.stringify({ rows: Array.from({ length: 25 }, (_, i) => `row${i}`) })} label="V" testId="v" />);
    expect(codeText()).toContain('row19');
    expect(codeText()).not.toContain('row20');
    fireEvent.click(screen.getByRole('button', { name: /5 more/ }));
    expect(codeText()).toContain('row24');
    expect(screen.queryByRole('button', { name: /more/ })).toBeNull();
  });

  it('copies the as-stored text, not the decorated view', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    const value = JSON.stringify({ args: JSON.stringify({ k: 1 }) });
    render(<JsonView value={value} label="V" testId="v" />);
    fireEvent.click(screen.getByRole('button', { name: 'Copy V' }));
    await waitFor(() => expect(writeText).toHaveBeenCalledWith(value));
  });

  it('searches, highlights and counts matches', () => {
    render(<JsonView value={JSON.stringify({ a: 'Needle one', b: 'needle two', c: 'hay' })} label="V" testId="v" />);
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search V' }), { target: { value: 'needle' } });
    expect(screen.getByTestId('v-matches')).toHaveTextContent('2 matches');
    expect(document.querySelectorAll('mark[data-match]')).toHaveLength(2);
  });

  it('marks the masking placeholders', () => {
    render(<JsonView value={JSON.stringify({ token: '[REDACTED_SECRET]', mail: 'a [REDACTED_EMAIL] b', k: '[secret withheld]' })} label="V" testId="v" />);
    const masked = Array.from(document.querySelectorAll('[data-token="masked"]')).map((e) => e.textContent);
    expect(masked).toEqual(['[REDACTED_SECRET]', '[REDACTED_EMAIL]', '[secret withheld]']);
  });
});
