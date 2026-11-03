// File: workflowLayoutClient.test.ts
// Proves the wire <-> canvas layout conversions, and that the HTTP client maps 404 to "never saved"
// and sends the documented PUT body, against a stubbed fetch (the real apiFetch runs).

import { afterEach, describe, expect, it, vi } from 'vitest';
import { HttpWorkflowLayoutClient, positionsToWire, wireToLayout } from './workflowLayoutClient';

afterEach(() => vi.unstubAllGlobals());

describe('wire conversions', () => {
  it('round-trips positions and direction', () => {
    const wire = { positions: positionsToWire(new Map([['a', { x: 1.5, y: 2 }]])), direction: 'vertical' };
    const layout = wireToLayout(wire);
    expect(layout.direction).toBe('vertical');
    expect(layout.positions.get('a')).toEqual({ x: 1.5, y: 2 });
  });

  it('drops entries with non-finite or missing coordinates and defaults an unknown direction to horizontal', () => {
    const layout = wireToLayout({ positions: { ok: { x: 1, y: 1 }, nan: { x: Number.NaN, y: 1 }, partial: { x: 3 } }, direction: 'sideways' });
    expect(Array.from(layout.positions.keys())).toEqual(['ok']);
    expect(layout.direction).toBe('horizontal');
  });

  it('tolerates a missing positions object', () => {
    expect(wireToLayout({}).positions.size).toBe(0);
  });
});

describe('HttpWorkflowLayoutClient', () => {
  it('returns null for a 404 (nothing saved yet)', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify({ title: 'none' }), { status: 404, headers: { 'Content-Type': 'application/problem+json' } })));
    expect(await new HttpWorkflowLayoutClient().load('wf-1')).toBeNull();
  });

  it('parses a saved layout', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(new Response(JSON.stringify({ workflowId: 'wf-1', positions: { a: { x: 5, y: 6 } }, direction: 'horizontal' }), { status: 200 })),
    );
    const layout = await new HttpWorkflowLayoutClient().load('wf-1');
    expect(layout?.positions.get('a')).toEqual({ x: 5, y: 6 });
  });

  it('PUTs positions and direction to the layouts route', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({}), { status: 200 }));
    vi.stubGlobal('fetch', fetchMock);
    await new HttpWorkflowLayoutClient().save('wf 1', { positions: new Map([['a', { x: 1, y: 2 }]]), direction: 'vertical' });
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe('/api/v1/workflow-studio/layouts/wf%201');
    expect(init.method).toBe('PUT');
    expect(JSON.parse(init.body)).toEqual({ positions: { a: { x: 1, y: 2 } }, direction: 'vertical' });
  });
});
