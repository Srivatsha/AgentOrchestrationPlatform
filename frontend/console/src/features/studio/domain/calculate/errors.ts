// File: errors.ts
// Reason codes, limits and the controlled failure type of the Calculate expression engine (TypeScript port of src/Expressions, specified by src/Expressions/GRAMMAR.md).
// The codes and the wording are part of the shared test vectors, so they are character for character the same as the C# engine. Wording never holds a data value.

/** Every stable reason code the engine can report (GRAMMAR section 6). */
export type ReasonCode =
  | 'InvalidCharacter' | 'Syntax' | 'InvalidName' | 'DuplicateName' | 'UnknownName' | 'UnknownFunction' | 'UnknownMethod'
  | 'InvalidLambda' | 'InvalidFormat' | 'WrongArguments' | 'NumberOutOfRange' | 'InvalidDate' | 'InvalidArgument'
  | 'MissingValue' | 'IndexOutOfRange' | 'TypeMismatch' | 'DivisionByZero' | 'Overflow' | 'EmptyList' | 'ExpressionTooLong'
  | 'TooManyLines' | 'TooManyReferences' | 'TooDeep' | 'ListTooLarge' | 'TextTooLong' | 'TooMuchWork' | 'InvalidText' | 'TimedOut' | 'InternalError';

/** The size limits of the engine (GRAMMAR section 7). */
export const LIMITS = {
  maxExpressionLength: 2000,
  maxLines: 50,
  maxReferences: 64,
  maxDepth: 32,
  maxListRows: 10_000,
  maxNameLength: 64,
  maxTextLength: 65_536,
  maxBindingLength: 500,
  maxRowVisits: 1_000_000,
  maxWorkUnits: 5_000_000,
  divisionWorkUnits: 8,
  workTextChars: 64,
  maxNumberTextLength: 400,
  maxNumberDigits: 28,
  divisionScale: 10,
} as const;

/**
 * The plain fallback wording of a code (used for a failed binding and for any code with no specific wording).
 * @param code The reason code.
 * @returns A sentence fragment with no line number and no value.
 */
export function describeCode(code: string): string {
  switch (code) {
    case 'InvalidCharacter': return 'a character that is not allowed here was found';
    case 'Syntax': return 'the expression is not written correctly';
    case 'InvalidName': return "the name before '=' is not allowed";
    case 'DuplicateName': return 'the name is already defined on an earlier line';
    case 'UnknownName': return 'the name is not defined on an earlier line';
    case 'UnknownFunction': return 'the function does not exist';
    case 'UnknownMethod': return 'the method does not exist';
    case 'InvalidLambda': return 'the lambda is not allowed here';
    case 'InvalidFormat': return 'the format is not allowed';
    case 'IndexOutOfRange': return 'the list has no row at that index';
    case 'WrongArguments': return 'a function was given the wrong arguments';
    case 'NumberOutOfRange': return 'the number is too large or too precise to hold exactly';
    case 'InvalidDate': return 'the value is not a valid ISO 8601 date';
    case 'InvalidArgument': return 'an argument is outside its allowed range';
    case 'MissingValue': return 'a value is missing';
    case 'TypeMismatch': return 'values of types that cannot be combined were used together';
    case 'DivisionByZero': return 'cannot divide by zero';
    case 'Overflow': return 'the result is too large or too precise to hold exactly';
    case 'EmptyList': return 'cannot average a list with no rows';
    case 'ExpressionTooLong': return 'the expression is longer than the expression limit';
    case 'TooManyLines': return 'there are more lines than the limit allows';
    case 'TooManyReferences': return 'the step uses more different values from the run than the limit allows';
    case 'TooDeep': return 'the expression is nested too deeply';
    case 'ListTooLarge': return 'the list has more rows than the limit allows';
    case 'TextTooLong': return 'the text is longer than the limit allows';
    case 'InvalidText': return 'the text is not valid Unicode (it holds a lone surrogate)';
    case 'TimedOut': return 'the calculation took too long and was stopped';
    case 'InternalError': return 'the calculation failed unexpectedly';
    case 'TooMuchWork': return 'more list rows would be read, or more work would be done, than the limit allows';
    default: return 'the calculation failed';
  }
}

/** A controlled failure of tokenizing, parsing or evaluating: a code, an authored wording and a position (never a data value). */
export class ExprError extends Error {
  /**
   * Creates the failure.
   * @param code The reason code.
   * @param opts detail: an authored identifier for the fallback wording; body: the specific wording (no line number, no full stop); suggestion; position: 0-based in the expression or -1; absoluteColumn: 1-based column for line-level failures, 0 when unset.
   */
  constructor(
    code: string,
    opts: { detail?: string | null; body?: string | null; suggestion?: string | null; position?: number; absoluteColumn?: number } = {},
  ) {
    super(code);
    this.code = code;
    this.detail = opts.detail ?? null;
    this.body = opts.body ?? null;
    this.suggestion = opts.suggestion ?? null;
    this.position = opts.position ?? -1;
    this.absoluteColumn = opts.absoluteColumn ?? 0;
  }

  /** The reason code. */
  readonly code: string;
  /** An authored identifier or reference, or null. */
  readonly detail: string | null;
  /** The specific wording, or null. */
  readonly body: string | null;
  /** The suggestion sentence, or null. */
  readonly suggestion: string | null;
  /** The 0-based position in the expression, or -1. */
  readonly position: number;
  /** The 1-based column in the physical line for line-level failures, or 0. */
  readonly absoluteColumn: number;

  /**
   * The same failure with a position.
   * @param position The 0-based position.
   * @returns A copy carrying the position.
   */
  withPosition(position: number): ExprError {
    return new ExprError(this.code, { detail: this.detail, body: this.body, suggestion: this.suggestion, position, absoluteColumn: this.absoluteColumn });
  }
}

/**
 * Renders one UTF-16 unit for a message: itself when printable ASCII, otherwise U+ and at least four upper-case hex digits.
 * @param c One character (one UTF-16 unit).
 * @returns The rendering.
 */
export function charText(c: string): string {
  const code = c.charCodeAt(0);
  return code >= 0x20 && code <= 0x7e ? c : 'U+' + code.toString(16).toUpperCase().padStart(4, '0');
}

/** True for an ASCII digit. */
export function isDigit(c: string | undefined): boolean {
  return c !== undefined && c >= '0' && c <= '9';
}

/** True for an ASCII letter. */
export function isLetter(c: string | undefined): boolean {
  return c !== undefined && ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'));
}

/** True for a space or a tab. */
export function isBlankChar(c: string | undefined): boolean {
  return c === ' ' || c === '\t';
}

/**
 * Trims spaces and tabs only, in one linear pass (no regular expression, so a very long run of blanks cannot make it slow).
 * @param s The text.
 * @returns The text without leading and trailing spaces and tabs.
 */
export function trimBlank(s: string): string {
  let start = 0;
  let end = s.length;
  while (start < end && isBlankChar(s[start])) start++;
  while (end > start && isBlankChar(s[end - 1])) end--;
  return s.slice(start, end);
}
