// File: ruleText.ts
// Builds the short rule a decision diamond shows on the canvas, in plain words, from the decision's own
// configuration (the Field, Operator and ExpectedValue properties of decisionNodeType.ts): for example
// `score ≥ 95?`. Display only; the saved properties are never changed. An unfinished decision reads
// "Set a rule", so a half-configured gateway is visibly waiting for its author. Pure functions: no React.

/** How each Operator value of the decision node type reads on the diamond: a symbol, so it fits. */
export const OPERATOR_SYMBOLS: Readonly<Record<string, string>> = {
  Equals: '=',
  NotEquals: '≠',
  GreaterThan: '>',
  GreaterThanOrEqual: '≥',
  LessThan: '<',
  LessThanOrEqual: '≤',
};

/** The wording shown for a decision that has no rule yet. */
export const UNSET_RULE_TEXT = 'Set a rule';

/** The most characters of rule text drawn on the diamond (the rest is cut with an ellipsis; the tooltip has it all). */
export const MAX_RULE_CHARS = 20;

/** The rule as the diamond shows it. */
export interface DecisionRuleText {
  /** What is drawn on the diamond (truncated). */
  readonly text: string;
  /** The full wording, for the tooltip and the screen-reader name. */
  readonly full: string;
  /** False when Field or ExpectedValue is missing, so the text is the "Set a rule" prompt. */
  readonly configured: boolean;
}

/**
 * Shortens a compare-with binding for the diamond.
 * @param binding The CompareWithBinding text, for example {{nodes.calc.output.tolerance}}.
 * @returns The name after the last dot (tolerance); the text itself when it is not a plain {{...}} reference.
 */
function compareWithLabel(binding: string): string {
  const match = /^\{\{\s*([^{}]*?)\s*\}\}$/.exec(binding);
  if (!match) return binding;
  const reference = match[1] ?? '';
  const name = reference.slice(reference.lastIndexOf('.') + 1);
  return name === '' ? reference : name;
}

/**
 * Formats a decision's rule.
 *
 * Steps:
 * 1. Read Field and the compare-with side (CompareWithBinding when set, shown by its name, else ExpectedValue), trimmed. If either is empty, the rule is unfinished: show "Set a rule".
 * 2. Turn Operator into its symbol; a blank Operator means Equals (the node type's default); an unknown one is shown as written.
 * 3. Join them as `<field> <symbol> <expected>?`.
 * 4. Cut the drawn text to MAX_RULE_CHARS with an ellipsis; the full text is returned beside it for the tooltip.
 */
export function formatDecisionRule(properties: Readonly<Record<string, string>>): DecisionRuleText {
  const field = (properties.Field ?? '').trim();
  const compareWith = (properties.CompareWithBinding ?? '').trim();
  // "Another value from the run": the diamond shows the value's name (the last part of the binding, e.g. tolerance); the tooltip has the whole binding.
  const expected = compareWith !== '' ? compareWithLabel(compareWith) : (properties.ExpectedValue ?? '').trim();
  if (field === '' || expected === '') return { text: UNSET_RULE_TEXT, full: `${UNSET_RULE_TEXT}: choose a field, an operator and an expected value`, configured: false };
  const operator = (properties.Operator ?? '').trim() || 'Equals';
  const symbol = OPERATOR_SYMBOLS[operator] ?? operator;
  const shortText = `${field} ${symbol} ${expected}?`;
  const full = compareWith !== '' ? `${field} ${symbol} ${compareWith}?` : shortText;
  const text = shortText.length > MAX_RULE_CHARS ? `${shortText.slice(0, MAX_RULE_CHARS - 1)}…` : shortText;
  return { text, full, configured: true };
}
