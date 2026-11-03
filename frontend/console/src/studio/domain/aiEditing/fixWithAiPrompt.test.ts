// File: fixWithAiPrompt.test.ts
// Proves the "Fix with AI" prefilled message carries the issue's code, message and node/edge, and
// that the prompt bus delivers a request exactly once, including one made before the chat panel
// subscribed.

import { describe, expect, it } from 'vitest';
import { requestAiPrompt, subscribeAiPrompts } from './aiPromptBus';
import { buildFixWithAiPrompt } from './fixWithAiPrompt';

describe('buildFixWithAiPrompt', () => {
  it('describes a blocking issue with its code, message, node and edge', () => {
    const text = buildFixWithAiPrompt({ severity: 'blocking', code: 'CYCLE_NO_EXIT', message: 'Loop has no exit.', nodeId: 'n1', edgeId: 'e2' });
    expect(text).toContain('blocking validation issue');
    expect(text).toContain('Code: CYCLE_NO_EXIT');
    expect(text).toContain('Message: Loop has no exit.');
    expect(text).toContain('Node: n1');
    expect(text).toContain('Edge: e2');
    expect(text).toContain('workflow-operations');
  });

  it('omits node/edge lines when the issue has none and calls a warning a warning', () => {
    const text = buildFixWithAiPrompt({ severity: 'warning', code: 'W1', message: 'm' });
    expect(text).toContain('validation warning');
    expect(text).not.toContain('Node:');
    expect(text).not.toContain('Edge:');
  });
});

describe('aiPromptBus', () => {
  it('delivers to a live subscriber, and holds a request made before anyone subscribed', () => {
    requestAiPrompt('early');
    const received: string[] = [];
    const unsubscribe = subscribeAiPrompts((p) => received.push(p));
    requestAiPrompt('live');
    unsubscribe();
    requestAiPrompt('after-unsubscribe');
    expect(received).toEqual(['early', 'live']);

    // The held 'after-unsubscribe' goes to the NEXT subscriber, once.
    const next: string[] = [];
    const unsub2 = subscribeAiPrompts((p) => next.push(p));
    unsub2();
    expect(next).toEqual(['after-unsubscribe']);
  });
});
