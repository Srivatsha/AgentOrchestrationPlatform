/**
 * File: agentsAsToolsHelp.test.ts
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). Proves the help pages carry the new screens: Agent Hub documents calling other agents (the section, the add list, the read-only rule, shared limits,
 * the Kind and Calls columns) and Runs documents reading the Called agents tree (short words, details, what is not stored).
 */
import { describe, expect, it } from 'vitest';
import { findGuidePage } from './guide';

describe('Agents as tools help', () => {
  it('documents calling other agents on the Agent Hub page', () => {
    const page = findGuidePage('agent-hub');
    expect(page?.headings.map((h) => h.text)).toContain('Calling other agents');
    const text = page?.markdown ?? '';
    expect(text).toContain('Agents this agent may call');
    expect(text).toContain('Can write');
    expect(text).toContain('shares the step');
    expect(text).toContain('**Calls** column');
  });

  it('documents the Called agents tree on the Runs page', () => {
    const page = findGuidePage('runs');
    expect(page?.headings.map((h) => h.text)).toContain('Called agents in a step');
    const text = page?.markdown ?? '';
    expect(text).toContain('Loop blocked');
    expect(text).toContain('Tokens and cost');
    expect(text).toContain('More not shown.');
  });
});
