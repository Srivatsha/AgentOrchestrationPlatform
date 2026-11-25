// File: ruleText.test.ts
// Proves the decision rule wording: symbols per operator, the default operator, truncation with the full
// text kept, and the "Set a rule" prompt for an unfinished decision.

import { describe, expect, it } from 'vitest';
import { MAX_RULE_CHARS, formatDecisionRule } from './ruleText';

describe('formatDecisionRule', () => {
  it('writes field, operator symbol and expected value as a question', () => {
    expect(formatDecisionRule({ Field: 'match', Operator: 'GreaterThanOrEqual', ExpectedValue: '95%' })).toEqual({ text: 'match ≥ 95%?', full: 'match ≥ 95%?', configured: true });
  });

  it.each([
    ['Equals', '='],
    ['NotEquals', '≠'],
    ['GreaterThan', '>'],
    ['LessThan', '<'],
    ['LessThanOrEqual', '≤'],
  ])('shows %s as %s', (operator, symbol) => {
    expect(formatDecisionRule({ Field: 'a', Operator: operator, ExpectedValue: '1' }).text).toBe(`a ${symbol} 1?`);
  });

  it('treats a blank operator as Equals and shows an unknown operator as written', () => {
    expect(formatDecisionRule({ Field: 'a', ExpectedValue: '1' }).text).toBe('a = 1?');
    expect(formatDecisionRule({ Field: 'a', Operator: 'Contains', ExpectedValue: '1' }).text).toBe('a Contains 1?');
  });

  it('truncates the drawn text but keeps the full rule for the tooltip', () => {
    const rule = formatDecisionRule({ Field: '{{nodes.score.output.confidence}}', Operator: 'GreaterThan', ExpectedValue: '0.95' });
    expect(rule.text).toHaveLength(MAX_RULE_CHARS);
    expect(rule.text.endsWith('…')).toBe(true);
    expect(rule.full).toBe('{{nodes.score.output.confidence}} > 0.95?');
  });

  it('prompts "Set a rule" when the field or the expected value is missing or blank', () => {
    expect(formatDecisionRule({})).toMatchObject({ text: 'Set a rule', configured: false });
    expect(formatDecisionRule({ Field: 'a', ExpectedValue: '  ' }).text).toBe('Set a rule');
    expect(formatDecisionRule({ Field: '', ExpectedValue: '1' }).text).toBe('Set a rule');
  });
});
