// File: engine.ts
// The public face of the Calculate expression engine in the Console (TypeScript port of ExpressionEngine.cs, specified by src/Expressions/GRAMMAR.md): split a step's text
// into lines, parse and check it (per-line name, inferred type and error with line, column, code, message and suggestion), find the binding references it uses, and
// evaluate it against already-resolved bindings. PURE and deterministic: no clock, no I/O, no eval, no dynamic code. A failure is a typed result and never an exception for
// bad input. A binding is a VALUE: the caller resolves each {{reference}} and the engine never looks inside it, so data that looks like an expression stays plain text.
// Messages name lines, columns and authored names only, never a bound value. The shared vectors in src/Expressions/test-vectors pin this port to the C# engine.

import { addDec, cmpDec, decFromInt, divDec, makeDec, mulDec, negDec, absDec, roundDec, subDec, ZERO, type Dec } from './decimal';
import { compareValues } from './compare';
import { daysBetween, formatDateOnly, parseIsoDate } from './dates';
import { ExprError, LIMITS, describeCode, isBlankChar, trimBlank } from './errors';
import { formatNumber, parseFormat, toLowerAscii, toUpperAscii, trimAscii } from './formats';
import { findBindings, tokenize, type Token } from './lexer';
import { isReserved, parseTokens, type Node, type ParseScope } from './parser';
import { boolV, canonical, dateV, numV, textV, type BindingValue, type ExprType, type NamedValue, type Row, type Scalar, type Value } from './values';

/** A failure of a Calculate step: the line, the value's name (when known), a stable code, a plain message without values, the column and a suggestion. */
export interface ExpressionFailure {
  readonly line: number;
  readonly name: string | null;
  readonly code: string;
  readonly message: string;
  readonly column: number;
  readonly suggestion: string | null;
}

/** The static check of one line. */
export interface LineDiagnostic {
  readonly line: number;
  readonly name: string | null;
  /** The type the line produces when known before a run ('any' when only a run can tell); null when the line has an error. */
  readonly outputType: ExprType | null;
  readonly error: ExpressionFailure | null;
}

interface ProgramLine {
  readonly lineNumber: number;
  readonly name: string;
  readonly root: Node;
  readonly expressionOffset: number;
}

/** A parsed step that can be evaluated any number of times. */
export interface ExpressionProgram {
  readonly lines: readonly ProgramLine[];
  /** The names the program defines, in order. */
  readonly names: readonly string[];
}

/** The result of parsing: the diagnostics of every line, and the program when there were no errors. */
export interface ParseResult {
  readonly diagnostics: readonly LineDiagnostic[];
  readonly program: ExpressionProgram | null;
  readonly isValid: boolean;
  /** The first error by line order, or null. */
  readonly firstError: ExpressionFailure | null;
}

/** The result of an evaluation. */
export interface EvaluationResult {
  readonly values: readonly NamedValue[];
  readonly failure: ExpressionFailure | null;
  readonly succeeded: boolean;
}

/** A binding reference found in a step's text. */
export interface BindingUse {
  readonly line: number;
  readonly reference: string;
}

/**
 * Splits a step's text into physical lines (on \n; a trailing \r is removed from each line).
 * @param text The step's text (null or undefined is empty).
 * @returns The lines; the line number of element i is i + 1.
 */
export function splitLines(text: string | null | undefined): string[] {
  if (text === null || text === undefined || text === '') return [];
  return text.split('\n').map((l) => (l.endsWith('\r') ? l.slice(0, -1) : l));
}

/** True when a line holds only spaces and tabs. */
function isBlank(line: string): boolean {
  return firstNonBlank(line) === line.length;
}

/** The 0-based index of the first character that is not a space or tab. */
function firstNonBlank(line: string): number {
  let i = 0;
  while (i < line.length && isBlankChar(line[i])) i++;
  return i;
}

/** True when name is 1 to 64 ASCII letters, digits or underscores, not starting with a digit. */
function isNameShape(name: string): boolean {
  return name.length !== 0 && name.length <= LIMITS.maxNameLength && /^[A-Za-z_][A-Za-z0-9_]*$/.test(name);
}

/** True when name has the right shape and is not a reserved word or function name. */
function isValidName(name: string): boolean {
  return isNameShape(name) && !isReserved(name);
}

/** Reads the name part of a line when it is a valid name, so diagnostics can show it even when the line has another error. */
function tryReadName(raw: string): string | null {
  const eq = raw.indexOf('=');
  if (eq < 0) return null;
  const name = trimBlank(raw.slice(0, eq));
  return isValidName(name) ? name : null;
}

/**
 * Builds the failure for a line: code, column and suggestion, and the message "Line n: reason." plus the suggestion.
 * @param line The line number.
 * @param name The line name or null.
 * @param ex The controlled failure.
 * @param expressionOffset The 0-based index of the expression's first character in the physical line.
 * @returns The failure.
 */
function fail(line: number, name: string | null, ex: ExprError, expressionOffset: number): ExpressionFailure {
  const column = ex.absoluteColumn > 0 ? ex.absoluteColumn : expressionOffset + Math.max(ex.position, 0) + 1;
  const body = ex.body ?? describeCode(ex.code) + (ex.detail === null ? '' : ` ('${ex.detail}')`);
  const message = `Line ${line}: ${body}.` + (ex.suggestion === null ? '' : ' ' + ex.suggestion);
  return { line, name, code: ex.code, message, column, suggestion: ex.suggestion };
}

/**
 * Collects the distinct binding references used in the first 50 non-blank lines, in order of first appearance.
 * @param lines The physical lines.
 * @returns The references (suggestion candidates).
 */
function collectReferences(lines: readonly string[]): string[] {
  const references: string[] = [];
  const seen = new Set<string>();
  let counted = 0;
  for (const raw of lines) {
    if (isBlank(raw)) continue;
    if (++counted > LIMITS.maxLines) break;
    const eq = raw.indexOf('=');
    if (eq < 0) continue;
    const expression = trimBlank(raw.slice(eq + 1));
    if (expression.length > LIMITS.maxExpressionLength) continue;
    for (const r of findBindings(expression)) {
      if (!seen.has(r)) {
        seen.add(r);
        references.push(r);
      }
    }
  }
  return references;
}

/**
 * Counts a line's distinct binding references against the per-step limit (security review N1).
 * @param tokens The line's tokens.
 * @param distinct The distinct reference texts seen so far in this step (case-sensitive, as written); updated here.
 * @param expressionOffset The 0-based column of the expression in the physical line.
 * @remarks Steps: for each Binding token in text order, skip a reference already seen; otherwise, when 64 are already counted, throw TooManyReferences at that reference (column of its opening braces); else remember it. A reference past the limit is not remembered, so every later new reference fails the same way.
 */
function checkReferenceLimit(tokens: readonly Token[], distinct: Set<string>, expressionOffset: number): void {
  for (const token of tokens) {
    if (token.kind !== 'Binding' || distinct.has(token.text)) continue;
    if (distinct.size >= LIMITS.maxReferences) {
      throw new ExprError('TooManyReferences', {
        body: `this step uses more than ${LIMITS.maxReferences} different values from the run`,
        absoluteColumn: expressionOffset + token.pos + 1,
      });
    }
    distinct.add(token.text);
  }
}

/**
 * Parses and checks a step's lines.
 * @param input The step's text, or its physical lines.
 * @returns The per-line diagnostics and, when valid, the program.
 * @remarks Steps: collect the binding references (suggestion candidates); walk the lines skipping blank ones; the 51st non-blank line is TooManyLines and the walk stops; per line find the first =, check the name (InvalidName, DuplicateName), check the expression (empty is Syntax, over 2,000 characters ExpressionTooLong), tokenize it whole, count its new distinct references against the limit of 64 (TooManyReferences), then parse it against the names so far; a line with an error still defines its name (type any) so later lines do not cascade; with no error return the program.
 */
export function parseExpressions(input: string | null | undefined | readonly string[]): ParseResult {
  const lines = typeof input === 'string' || input === null || input === undefined ? splitLines(input) : input;
  const diagnostics: LineDiagnostic[] = [];
  const programLines: ProgramLine[] = [];
  const names = new Map<string, ExprType>();
  const nameOrder: string[] = [];
  const references = collectReferences(lines);
  const distinctReferences = new Set<string>();
  let failed = false;
  let nonBlank = 0;
  for (let index = 0; index < lines.length; index++) {
    const raw = lines[index]!;
    if (isBlank(raw)) continue;
    const lineNumber = index + 1;
    const firstColumn = firstNonBlank(raw) + 1;
    if (++nonBlank > LIMITS.maxLines) {
      const tooMany = new ExprError('TooManyLines', { body: 'there are more than 50 lines; at most 50 are allowed', absoluteColumn: firstColumn });
      diagnostics.push({ line: lineNumber, name: null, outputType: null, error: fail(lineNumber, null, tooMany, 0) });
      failed = true;
      break;
    }
    let name: string | null = null;
    let expressionOffset = 0;
    try {
      const eq = raw.indexOf('=');
      if (eq < 0) throw new ExprError('Syntax', { body: "this line has no '='; write each line as name = expression", absoluteColumn: firstColumn });
      const namePart = trimBlank(raw.slice(0, eq));
      if (!isValidName(namePart)) {
        throw new ExprError('InvalidName', {
          body: isNameShape(namePart)
            ? `'${namePart}' is a keyword or function name and cannot be used as a name`
            : 'the name before \'=\' is not valid; use 1 to 64 letters, digits or underscores, not starting with a digit',
          absoluteColumn: firstColumn,
        });
      }
      name = namePart;
      if (names.has(name)) {
        const duplicate = name;
        name = null;
        throw new ExprError('DuplicateName', { body: `'${duplicate}' is already defined on an earlier line`, absoluteColumn: firstColumn });
      }
      const rest = raw.slice(eq + 1);
      expressionOffset = eq + 1 + firstNonBlank(rest);
      const expression = trimBlank(rest);
      if (expression.length === 0) throw new ExprError('Syntax', { body: "there is nothing after '='; write the expression to calculate", absoluteColumn: eq + 1 });
      if (expression.length > LIMITS.maxExpressionLength) {
        throw new ExprError('ExpressionTooLong', { body: 'the expression is longer than 2000 characters', absoluteColumn: expressionOffset + 1 });
      }
      const scope: ParseScope = { names, nameOrder, references };
      const tokens = tokenize(expression);
      checkReferenceLimit(tokens, distinctReferences, expressionOffset);
      const root = parseTokens(tokens, scope);
      names.set(name, root.type);
      nameOrder.push(name);
      programLines.push({ lineNumber, name, root, expressionOffset });
      diagnostics.push({ line: lineNumber, name, outputType: root.type, error: null });
    } catch (ex) {
      if (!(ex instanceof ExprError)) throw ex;
      failed = true;
      if (name !== null) {
        names.set(name, 'any');
        nameOrder.push(name);
      }
      const shown = name ?? tryReadName(raw);
      diagnostics.push({ line: lineNumber, name: shown, outputType: null, error: fail(lineNumber, shown, ex, expressionOffset) });
    }
  }
  const program: ExpressionProgram | null = failed ? null : { lines: programLines, names: programLines.map((l) => l.name) };
  return { diagnostics, program, isValid: program !== null, firstError: diagnostics.find((d) => d.error !== null)?.error ?? null };
}

/** The same as parseExpressions (the live check and draft validation use the diagnostics). */
export function validateExpressions(input: string | null | undefined | readonly string[]): ParseResult {
  return parseExpressions(input);
}

/**
 * Finds the binding references a step's text uses, so the caller can resolve them before evaluating.
 * @param text The step's text.
 * @returns Each reference with its line, in order; text literals are skipped; lines that do not tokenize contribute nothing.
 */
export function findBindingUses(text: string | null | undefined): BindingUse[] {
  const result: BindingUse[] = [];
  const lines = splitLines(text);
  lines.forEach((line, index) => {
    const eq = line.indexOf('=');
    if (eq < 0 || isBlank(line)) return;
    const expression = trimBlank(line.slice(eq + 1));
    if (expression.length > LIMITS.maxExpressionLength) return;
    for (const r of findBindings(expression)) result.push({ line: index + 1, reference: r });
  });
  return result;
}

/**
 * Parses and evaluates a step's text.
 * @param text The step's text.
 * @param bindings The resolved bindings by reference text; an absent reference is a missing value.
 * @returns The named values in line order, or the failure.
 */
export function evaluateExpressions(text: string | null | undefined, bindings: ReadonlyMap<string, BindingValue>): EvaluationResult {
  const parsed = parseExpressions(text);
  if (parsed.program === null) return { values: [], failure: parsed.firstError, succeeded: false };
  return evaluateProgram(parsed.program, bindings);
}

/**
 * Evaluates a parsed program.
 * @param program The program from parseExpressions.
 * @param bindings The resolved bindings by reference text.
 * @returns The named values in line order, or the failure of the first line that fails.
 * @remarks Steps: evaluate the lines in order, each with the values of earlier lines in scope; a line whose result is a list is refused (TypeMismatch); text over 65,536 characters is TextTooLong; a failing line stops the evaluation with its line, column and code.
 */
export function evaluateProgram(program: ExpressionProgram, bindings: ReadonlyMap<string, BindingValue>): EvaluationResult {
  const ev = new Evaluator(bindings);
  const values: NamedValue[] = [];
  const scope = new Map<string, Value>();
  for (const line of program.lines) {
    try {
      const value = ev.eval(line.root, scope);
      if (value.t === 'list') {
        throw line.root.k === 'binding' ? listUsed(line.root) : new ExprError('TypeMismatch', { body: "a line's result cannot be a list", position: line.root.pos });
      }
      if (value.t === 'text' && value.v.length > LIMITS.maxTextLength) {
        throw new ExprError('TextTooLong', { body: 'the text is longer than 65536 characters', position: line.root.pos });
      }
      scope.set(line.name, value);
      values.push({ name: line.name, value });
    } catch (ex) {
      if (!(ex instanceof ExprError)) throw ex;
      return { values: [], failure: fail(line.lineNumber, line.name, ex, line.expressionOffset), succeeded: false };
    }
  }
  return { values, failure: null, succeeded: true };
}

/** Builds the failure for a list used where a single value is needed, with the list suggestion when the list came straight from a binding. */
function listUsed(node: Node): ExprError {
  if (node.k === 'binding') {
    const reference = '{{' + node.ref + '}}';
    return new ExprError('TypeMismatch', {
      body: `'${reference}' is a list, not a single value`,
      suggestion: `Use ${reference}.Sum(r => r.Field) to add a field, ${reference}.Count() to count rows, or ${reference}[0].Field to read one row.`,
      position: node.pos,
    });
  }
  return new ExprError('TypeMismatch', { body: 'a list cannot be used as a single value', position: node.pos });
}

/** The lower-case type word of a value. */
function typeName(v: Value): string {
  return v.t;
}

/** Requires a single value (not a list). */
function scalar(node: Node, v: Value): Scalar {
  if (v.t === 'list') throw listUsed(node);
  return v;
}

/** Requires a number. */
function numberOf(node: Node, v: Value): Dec {
  if (scalar(node, v).t !== 'number') throw new ExprError('TypeMismatch', { body: `expected a number but found ${typeName(v)}`, position: node.pos });
  return (v as Extract<Scalar, { t: 'number' }>).n;
}

/** Requires text. */
function textOf(node: Node, v: Value): string {
  if (scalar(node, v).t !== 'text') throw new ExprError('TypeMismatch', { body: `expected text but found ${typeName(v)}`, position: node.pos });
  return (v as Extract<Scalar, { t: 'text' }>).v;
}

/** Requires a yes/no value. */
function boolOf(node: Node, v: Value): boolean {
  if (scalar(node, v).t !== 'bool') throw new ExprError('TypeMismatch', { body: `expected true or false but found ${typeName(v)}`, position: node.pos });
  return (v as Extract<Scalar, { t: 'bool' }>).v;
}

/** Requires a list. */
function listRows(node: Node, v: Value): readonly Row[] {
  if (v.t !== 'list') throw new ExprError('TypeMismatch', { body: `expected a list but found ${typeName(v)}`, position: node.pos });
  return v.rows;
}

/** Reads a date argument: a date value, or text in an accepted ISO 8601 form (ms since the epoch). */
function asDate(node: Node, v: Value): number {
  if (v.t === 'date') return v.ms;
  if (scalar(node, v).t !== 'text') throw new ExprError('TypeMismatch', { body: `expected a date or ISO date text but found ${typeName(v)}`, position: node.pos });
  const parsed = parseIsoDate((v as Extract<Scalar, { t: 'text' }>).v);
  if (parsed === null) {
    throw new ExprError('InvalidDate', { body: 'the text is not a valid ISO 8601 date; use yyyy-MM-dd or yyyy-MM-ddTHH:mm:ssZ', position: node.pos });
  }
  return parsed;
}

/** The overflow failure (no position; the evaluator fills in the node's). */
function overflow(position = -1): ExprError {
  return new ExprError('Overflow', { body: 'the result is too large or too precise to hold exactly', position });
}

/** The average of a total over a row count; EmptyList when there are no rows. */
function average(total: Dec, count: number): Scalar {
  if (count === 0) throw new ExprError('EmptyList', { body: 'cannot average a list with no rows' });
  const q = divDec(total, decFromInt(count));
  if (q === null) throw overflow();
  return numV(q);
}

/** Evaluates a syntax tree against resolved bindings and earlier values. */
class Evaluator {
  private readonly bindings: ReadonlyMap<string, BindingValue>;
  private rowVisits = 0;
  private work = 0;
  private row: Row | null = null;

  /**
   * Creates an evaluator.
   * @param bindings The resolved bindings by reference text.
   */
  constructor(bindings: ReadonlyMap<string, BindingValue>) {
    this.bindings = bindings;
  }

  /**
   * Charges work units against the evaluation's budget (GRAMMAR section 7, Work budget).
   * @param units The units to add (0 or more).
   * @param position The 0-based position the failure points at, or -1 to let the node being evaluated supply its own.
   * @remarks Steps: add the units; when the running total exceeds 5,000,000 fail with TooMuchWork (a total of exactly 5,000,000 passes). The charge is made before the work is done.
   */
  private charge(units: number, position = -1): void {
    this.work += units;
    if (this.work > LIMITS.maxWorkUnits) {
      throw new ExprError('TooMuchWork', { body: 'the calculation would do more than 5000000 units of work', position });
    }
  }

  /**
   * Evaluates one node, giving a failure without a position the position of the node.
   * @param node The node.
   * @param scope The values of earlier lines by name.
   * @returns The value.
   * @remarks Steps: charge one work unit for the node (inside the try, so a budget failure points at this node); evaluate it; a failure with no position yet (the innermost failing node is reached first) takes this node's position and is rethrown.
   */
  eval(node: Node, scope: ReadonlyMap<string, Value>): Value {
    try {
      this.charge(1);
      return this.evalCore(node, scope);
    } catch (ex) {
      if (ex instanceof ExprError && ex.position < 0) throw ex.withPosition(node.pos);
      throw ex;
    }
  }

  /**
   * Evaluates one node.
   * @remarks Steps: literals return themselves; a name reads the scope; a binding reads the resolved binding; operands are evaluated left to right and type-checked afterwards, except and/or and the ternary which short-circuit; calls and methods evaluate their arguments then apply the function. Recursion depth is bounded by the parser's nesting limit.
   */
  private evalCore(node: Node, scope: ReadonlyMap<string, Value>): Value {
    switch (node.k) {
      case 'num': return numV(node.value);
      case 'text': return textV(node.value);
      case 'bool': return boolV(node.value);
      case 'name': return scope.get(node.name)!;
      case 'binding': return this.readBinding(node.ref);
      case 'rowfield': return this.readRowField(node.field);
      case 'neg': return numV(negDec(numberOf(node.operand, this.eval(node.operand, scope))));
      case 'not': return boolV(!boolOf(node.operand, this.eval(node.operand, scope)));
      case 'ternary': {
        const condition = boolOf(node.cond, this.eval(node.cond, scope));
        return this.eval(condition ? node.then : node.else, scope);
      }
      case 'logic': {
        for (const operand of node.operands) {
          if (boolOf(operand, this.eval(operand, scope)) !== node.isAnd) return boolV(!node.isAnd);
        }
        return boolV(node.isAnd);
      }
      case 'compare': {
        const left = scalar(node.left, this.eval(node.left, scope));
        const right = scalar(node.right, this.eval(node.right, scope));
        this.charge(left.t === 'text' && right.t === 'text' ? textUnits(left.v.length + right.v.length) : 0);
        const r = compareValues(left, right, node.op);
        if (r.ok) return boolV(r.value);
        throw r.errorCode === 'TypeMismatch'
          ? new ExprError('TypeMismatch', { body: `cannot compare ${typeName(left)} with ${typeName(right)}` })
          : new ExprError(r.errorCode);
      }
      case 'arith': return this.evalArithmetic(node, scope);
      case 'call': return this.evalCall(node, scope);
      case 'method': return this.evalMethod(node, scope);
      case 'index': return this.evalIndexField(node, scope);
    }
  }

  /**
   * Evaluates a flat chain of + - * / left to right with exact decimal arithmetic.
   * @remarks Steps: evaluate the first operand; for each step evaluate the next operand, then require both to be numbers (TypeMismatch at the operand), charge the step (1 unit, 8 for a division, at the operator), refuse division by zero, compute exactly, and map a result that does not fit to Overflow (both at the operator).
   */
  private evalArithmetic(node: Extract<Node, { k: 'arith' }>, scope: ReadonlyMap<string, Value>): Value {
    let accumulator = this.eval(node.first, scope);
    let accumulatorNode: Node = node.first;
    for (const step of node.rest) {
      const right = this.eval(step.operand, scope);
      const a = numberOf(accumulatorNode, accumulator);
      const b = numberOf(step.operand, right);
      this.charge(step.op === '/' ? LIMITS.divisionWorkUnits : 1, step.pos);
      let result: Dec | null;
      if (step.op === '+') result = addDec(a, b);
      else if (step.op === '-') result = subDec(a, b);
      else if (step.op === '*') result = mulDec(a, b);
      else {
        if (b.m === 0n) throw new ExprError('DivisionByZero', { body: 'cannot divide by zero', position: step.pos });
        result = divDec(a, b);
      }
      if (result === null) throw overflow(step.pos);
      accumulator = numV(result);
      accumulatorNode = step.operand;
    }
    return accumulator;
  }

  /**
   * Evaluates a call to one of the built-in functions.
   * @remarks Steps: sum, avg and count evaluate their list and count rows read against the work limit; join, string.Join, days and date have their own argument rules; abs, round, min, max require number arguments.
   */
  private evalCall(call: Extract<Node, { k: 'call' }>, scope: ReadonlyMap<string, Value>): Value {
    const args = call.args;
    switch (call.fn) {
      case 'sum': case 'avg': case 'count': {
        const rows = listRows(args[0]!, this.eval(args[0]!, scope));
        if (call.fn === 'count') return numV(decFromInt(rows.length));
        const field = (args[1] as Extract<Node, { k: 'text' }>).value;
        let total: Dec = ZERO;
        for (const row of rows) {
          this.countRow();
          this.charge(1);
          const cell = row.get(field);
          if (cell === undefined) throw new ExprError('MissingValue', { body: `a row has no value for field '${field}'` });
          const next = addDec(total, numberOf(args[1]!, cell));
          if (next === null) throw overflow();
          total = next;
        }
        return call.fn === 'sum' ? numV(total) : average(total, rows.length);
      }
      case 'join': {
        const values = args.map((a) => ({ node: a, value: this.eval(a, scope) }));
        let text = '';
        for (const { node, value } of values) {
          text += canonical(scalar(node, value));
          checkLength(text);
        }
        this.charge(textUnits(text.length));
        return textV(text);
      }
      case 'string.Join': {
        const values = args.map((a) => ({ node: a, value: this.eval(a, scope) }));
        const separator = textOf(values[0]!.node, values[0]!.value);
        let text = '';
        for (let i = 1; i < values.length; i++) {
          if (i > 1) text += separator;
          text += canonical(scalar(values[i]!.node, values[i]!.value));
          checkLength(text);
        }
        this.charge(textUnits(text.length));
        return textV(text);
      }
      case 'days': {
        const first = this.eval(args[0]!, scope);
        const second = this.eval(args[1]!, scope);
        this.charge(dateTextUnits(first) + dateTextUnits(second));
        return numV(decFromInt(daysBetween(asDate(args[0]!, first), asDate(args[1]!, second))));
      }
      case 'date': {
        const argument = this.eval(args[0]!, scope);
        this.charge(dateTextUnits(argument));
        return dateV(asDate(args[0]!, argument));
      }
      default:
        break;
    }
    const evaluated = args.map((a) => ({ node: a, value: this.eval(a, scope) }));
    const numbers = evaluated.map((a) => numberOf(a.node, a.value));
    switch (call.fn) {
      case 'abs': return numV(absDec(numbers[0]!));
      case 'round': {
        const digits = numbers[1]!;
        if (digits.s !== 0 || digits.m < 0n || digits.m > 10n) {
          throw new ExprError('InvalidArgument', { body: 'the digits of round must be a whole number from 0 to 10', position: args[1]!.pos });
        }
        return numV(roundDec(numbers[0]!, Number(digits.m)));
      }
      case 'min': return numV(numbers.reduce((a, b) => (cmpDec(b, a) < 0 ? b : a)));
      case 'max': return numV(numbers.reduce((a, b) => (cmpDec(b, a) > 0 ? b : a)));
      default:
        throw new ExprError('UnknownFunction', { detail: call.fn });
    }
  }

  /**
   * Evaluates a method call: Count, Sum, Average, Any, All, ToUpper, ToLower, Trim or ToString.
   * @remarks Work: ToUpper, ToLower and Trim charge by the receiver length, ToString() by the result length, ToString(format) 1 unit. Steps: evaluate the receiver; Count needs a list; Sum, Average, Any, All need a list and run the lambda per row; ToUpper, ToLower, Trim need text and map ASCII only; ToString() gives the canonical text; ToString(format) needs a number with a numeric format or a date with yyyy-MM-dd.
   */
  private evalMethod(method: Extract<Node, { k: 'method' }>, scope: ReadonlyMap<string, Value>): Value {
    const receiver = this.eval(method.receiver, scope);
    switch (method.method) {
      case 'Count': return numV(decFromInt(listRows(method.receiver, receiver).length));
      case 'Sum': case 'Average': case 'Any': case 'All':
        return this.evalLambdaMethod(method, listRows(method.receiver, receiver), scope);
      case 'ToUpper': return textV(toUpperAscii(this.chargedText(method.receiver, receiver)));
      case 'ToLower': return textV(toLowerAscii(this.chargedText(method.receiver, receiver)));
      case 'Trim': return textV(trimAscii(this.chargedText(method.receiver, receiver)));
      case 'ToString': {
        const value = scalar(method.receiver, receiver);
        if (method.args.length === 0) {
          const shownText = canonical(value);
          this.charge(textUnits(shownText.length));
          return textV(shownText);
        }
        const formatNode = method.args[0] as Extract<Node, { k: 'text' }>;
        const parsed = parseFormat(formatNode.value)!;
        if (value.t !== 'number' && value.t !== 'date') {
          throw new ExprError('TypeMismatch', { body: `ToString with a format needs a number or a date but found ${typeName(value)}`, position: method.receiver.pos });
        }
        if (parsed.isDate) {
          this.charge(1);
          if (value.t === 'date') return textV(formatDateOnly(value.ms));
          throw new ExprError('InvalidFormat', { body: 'the format yyyy-MM-dd is for dates but the value is a number', position: formatNode.pos });
        }
        this.charge(1);
        if (value.t === 'number') return textV(formatNumber(value.n, parsed.numeric!));
        throw new ExprError('InvalidFormat', { body: 'a numeric format needs a number but the value is a date', position: formatNode.pos });
      }
      default:
        throw new ExprError('UnknownMethod', { detail: method.method });
    }
  }

  /**
   * Runs Sum, Average, Any or All over the rows of a list.
   * @remarks Steps: for each row count one row read (TooMuchWork past 1,000,000) and charge one work unit, bind the row, evaluate the body, then add (Sum, Average) or test (Any, All, stopping at the first deciding row); the row binding is always restored afterwards.
   */
  private evalLambdaMethod(method: Extract<Node, { k: 'method' }>, rows: readonly Row[], scope: ReadonlyMap<string, Value>): Value {
    const body = method.body!;
    let total: Dec = ZERO;
    const previous = this.row;
    try {
      for (const row of rows) {
        this.countRow();
        this.charge(1);
        this.row = row;
        const value = this.eval(body, scope);
        if (method.method === 'Sum' || method.method === 'Average') {
          const next = addDec(total, numberOf(body, value));
          if (next === null) throw overflow();
          total = next;
        } else if (method.method === 'Any') {
          if (boolOf(body, value)) return boolV(true);
        } else if (!boolOf(body, value)) {
          return boolV(false);
        }
      }
    } finally {
      this.row = previous;
    }
    switch (method.method) {
      case 'Sum': return numV(total);
      case 'Average': return average(total, rows.length);
      case 'Any': return boolV(false);
      default: return boolV(true);
    }
  }

  /** Reads list[n].Field: the receiver must be a list; an index past the last row is IndexOutOfRange; a row without the field is MissingValue. */
  private evalIndexField(node: Extract<Node, { k: 'index' }>, scope: ReadonlyMap<string, Value>): Value {
    const rows = listRows(node.list, this.eval(node.list, scope));
    if (node.index >= rows.length) throw new ExprError('IndexOutOfRange', { body: `the list has no row at index ${node.index}` });
    const cell = rows[node.index]!.get(node.field);
    if (cell === undefined) throw new ExprError('MissingValue', { body: `row ${node.index} has no value for field '${node.field}'` });
    return cell;
  }

  /** Reads a field of the current lambda row. */
  private readRowField(field: string): Value {
    const cell = this.row?.get(field);
    if (cell === undefined) throw new ExprError('MissingValue', { body: `a row has no value for field '${field}'` });
    return cell;
  }

  /**
   * Requires text and charges the text operation that is about to read it.
   * @param node The node that produced the value.
   * @param value The value.
   * @returns The text.
   * @remarks Steps: require text (TypeMismatch otherwise); charge ceil(length / 64) work units.
   */
  private chargedText(node: Node, value: Value): string {
    const text = textOf(node, value);
    this.charge(textUnits(text.length));
    return text;
  }

  /** Counts one list row read against the row limit (TooMuchWork past 1,000,000 in one evaluation; the work budget is charged separately). */
  private countRow(): void {
    if (++this.rowVisits > LIMITS.maxRowVisits) throw new ExprError('TooMuchWork', { body: 'more than 1000000 list rows would be read' });
  }

  /**
   * Reads a resolved binding as a value.
   * @remarks Steps: an absent binding is MissingValue; a failed binding carries its code; a list over 10,000 rows is ListTooLarge; a text over 65,536 characters is TextTooLong.
   */
  private readBinding(reference: string): Value {
    const shown = '{{' + reference + '}}';
    const binding = this.bindings.get(reference);
    if (binding === undefined) throw new ExprError('MissingValue', { detail: shown, body: `'${shown}' has no value` });
    if ('errorCode' in binding) throw new ExprError(binding.errorCode, { detail: shown, body: `${describeCode(binding.errorCode)} (in '${shown}')` });
    const value = binding.value;
    if (value.t === 'list' && value.rows.length > LIMITS.maxListRows) throw new ExprError('ListTooLarge', { body: 'the list has more than 10000 rows' });
    if (value.t === 'text' && value.v.length > LIMITS.maxTextLength) throw new ExprError('TextTooLong', { body: 'the text is longer than 65536 characters' });
    return value;
  }
}

/** The work units of a text operation over n characters: ceil(n / 64), 0 for none. */
function textUnits(characters: number): number {
  return Math.ceil(characters / LIMITS.workTextChars);
}

/** The work units for reading a date argument: the text units of its text, or 0 when it is already a date. */
function dateTextUnits(value: Value): number {
  return value.t === 'text' ? textUnits(value.v.length) : 0;
}

/** Refuses text longer than the text limit. */
function checkLength(text: string): void {
  if (text.length > LIMITS.maxTextLength) throw new ExprError('TextTooLong', { body: 'the text is longer than 65536 characters' });
}

// Re-exported for callers that build numbers.
export { makeDec };
