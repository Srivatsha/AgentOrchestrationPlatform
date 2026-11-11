/**
 * File: CodeBlock.test.tsx
 * Tests the shared code viewer: token classes per JSON token type, collapse and expand, copy, escaping,
 * long-value shortening with "show more", and on-demand language colouring. Also covers JsonView's
 * formatting, its invalid-JSON fallback and the inline cell rendering.
 */
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { CodeBlock } from './CodeBlock';
import { JsonInline, JsonView } from './JsonView';

afterEach(() => vi.restoreAllMocks());

const SAMPLE = '{"name":"a","count":3,"ok":true,"none":null,"list":[1,2]}';

describe('CodeBlock', () => {
  it('colours each JSON token type with its syntax token class', () => {
    render(<CodeBlock code={JSON.stringify(JSON.parse(SAMPLE), null, 2)} language="json" label="Sample" testId="cb" />);
    const area = screen.getByTestId('cb');
    const classOf = (kind: string, text: string) => within(area).getAllByText(text).find((e) => e.getAttribute('data-token') === kind)?.className;
    expect(classOf('key', '"name"')).toContain('text-syn-key');
    expect(classOf('string', '"a"')).toContain('text-syn-string');
    expect(classOf('number', '3')).toContain('text-syn-number');
    expect(classOf('boolean', 'true')).toContain('text-syn-boolean');
    expect(classOf('null', 'null')).toContain('text-syn-null');
    expect(classOf('punct', '{')).toContain('text-syn-punct');
  });

  it('is labelled read-only, keyboard focusable, and shows exactly the code it was given', () => {
    render(<CodeBlock code={'{\n  "a": 1\n}'} language="json" label="Sample" testId="cb" />);
    const region = screen.getByRole('region', { name: 'Sample (read-only)' });
    expect(region).toHaveAttribute('tabindex', '0');
    expect(region.textContent).toBe('{  "a": 1}');
  });

  it('escapes content instead of rendering it as HTML', () => {
    const { container } = render(<CodeBlock code={'{"x":"<img src=x onerror=alert(1)>"}'} language="json" label="Sample" />);
    expect(container.querySelector('img')).toBeNull();
    expect(container.textContent).toContain('<img src=x onerror=alert(1)>');
  });

  it('collapses and expands an object, hiding its lines and showing the closer', () => {
    render(<CodeBlock code={'{\n  "a": {\n    "b": 1\n  }\n}'} language="json" label="Sample" testId="cb" />);
    expect(screen.getByText('"b"')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Collapse block starting on line 2' }));
    expect(screen.queryByText('"b"')).toBeNull();
    expect(screen.getByRole('button', { name: 'Expand block starting on line 2' })).toHaveAttribute('aria-expanded', 'false');
    fireEvent.click(screen.getByRole('button', { name: 'Expand block starting on line 2' }));
    expect(screen.getByText('"b"')).toBeInTheDocument();
  });

  it('collapses and expands everything from the toolbar', () => {
    render(<CodeBlock code={'{\n  "a": [\n    1\n  ]\n}'} language="json" label="Sample" />);
    fireEvent.click(screen.getByRole('button', { name: 'Collapse all' }));
    expect(screen.queryByText('1')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Expand all' }));
    expect(screen.getByText('1')).toBeInTheDocument();
  });

  it('copies the full original text, not only what is visible, and says so', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    const code = Array.from({ length: 30 }, (_, i) => `line ${i}`).join('\n');
    render(<CodeBlock code={code} label="Sample" maxLines={5} />);
    fireEvent.click(screen.getByRole('button', { name: 'Copy Sample' }));
    await waitFor(() => expect(writeText).toHaveBeenCalledWith(code));
    expect(await screen.findByText('Copied')).toBeInTheDocument();
  });

  it('toggles wrapping', () => {
    render(<CodeBlock code="a long line" label="Sample" testId="cb" />);
    const wrap = screen.getByRole('button', { name: 'Wrap' });
    expect(wrap).toHaveAttribute('aria-pressed', 'false');
    fireEvent.click(wrap);
    expect(wrap).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByTestId('cb').querySelector('.whitespace-pre-wrap')).not.toBeNull();
  });

  it('shortens a long value and reveals the rest with "Show more"', () => {
    const code = Array.from({ length: 30 }, (_, i) => `row ${i}`).join('\n');
    render(<CodeBlock code={code} label="Sample" testId="cb" maxLines={10} />);
    expect(screen.queryByText('row 20')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Show 20 more lines' }));
    expect(screen.getByText('row 29')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /more lines/ })).toBeNull();
  });

  it('loads a language on demand and then colours it', async () => {
    render(<CodeBlock code="SELECT 1" language="sql" label="Query" testId="cb" />);
    await waitFor(() => expect(within(screen.getByTestId('cb')).getByText('SELECT').getAttribute('data-token')).toBe('keyword'));
    expect(screen.getByTestId('cb').textContent).toBe('SELECT 1');
  });
});

describe('JsonView', () => {
  it('pretty-prints JSON text with whitespace changes only', () => {
    render(<JsonView value={'{"claim":48213,"big":12345678901234567890}'} label="Run input" testId="jv" />);
    expect(screen.getByTestId('jv').textContent).toBe('{  "claim": 48213,  "big": 12345678901234567890}');
    expect(screen.queryByText(/Not valid JSON/)).toBeNull();
  });

  it('pretty-prints a parsed value', () => {
    render(<JsonView value={{ a: [1] }} label="Value" testId="jv" />);
    expect(screen.getByTestId('jv').textContent).toBe('{  "a": [    1  ]}');
  });

  it('falls back to the untouched text with a clear note when it is not valid JSON', () => {
    render(<JsonView value={'{"a": 1,'} label="Run input" testId="jv" />);
    expect(screen.getByText('Not valid JSON. Shown exactly as received.')).toBeInTheDocument();
    expect(screen.getByTestId('jv').textContent).toBe('{"a": 1,');
    expect(screen.getByTestId('jv')).toHaveAttribute('data-language', 'text');
  });

  it('says so for an empty string', () => {
    render(<JsonView value="  " label="Run input" />);
    expect(screen.getByText('Empty.')).toBeInTheDocument();
  });
});

describe('JsonInline', () => {
  it('colours a preview and keeps its text exactly, even when truncated', () => {
    const { container } = render(<JsonInline text={'{"a":1,"b":"tru'} />);
    expect(container.textContent).toBe('{"a":1,"b":"tru');
    expect(container.querySelector('[data-token="key"]')?.textContent).toBe('"a"');
    expect(container.querySelector('[data-token="number"]')?.textContent).toBe('1');
  });
});
