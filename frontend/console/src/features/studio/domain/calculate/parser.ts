// File: parser.ts
// The recursive-descent parser of the Calculate expression engine and the syntax tree it builds (TypeScript port of Parser.cs; grammar and precedence in
// src/Expressions/GRAMMAR.md). Recursion is guarded by an explicit nesting counter (32), and chains of binary operators are held flat and parsed in loops, so no input
// overflows the call stack. The parser resolves names against earlier lines, checks function, method and argument rules, enforces the lambda rules, and infers the static
// type of each expression where that is known before a run. It builds a tree of known node kinds only: no eval, no dynamic dispatch, no user code.

import { type Dec, parseDec } from './decimal';
import { ExprError, LIMITS } from './errors';
import { closest, parseFormat, toLowerAscii, type Candidate } from './formats';
import type { CompareOp } from './compare';
import type { Token } from './lexer';
import type { ExprType } from './values';

/** Fields every node carries: the static type known before a run, and the 0-based position failures of this node point at. */
interface Base {
  readonly type: ExprType;
  readonly pos: number;
}

/** A syntax tree node. */
export type Node =
  | (Base & { readonly k: 'num'; readonly value: Dec })
  | (Base & { readonly k: 'text'; readonly value: string })
  | (Base & { readonly k: 'bool'; readonly value: boolean })
  | (Base & { readonly k: 'binding'; readonly ref: string })
  | (Base & { readonly k: 'name'; readonly name: string })
  | (Base & { readonly k: 'call'; readonly fn: string; readonly args: readonly Node[] })
  | (Base & { readonly k: 'method'; readonly receiver: Node; readonly method: string; readonly args: readonly Node[]; readonly body: Node | null })
  | (Base & { readonly k: 'rowfield'; readonly field: string })
  | (Base & { readonly k: 'index'; readonly list: Node; readonly index: number; readonly field: string })
  | (Base & { readonly k: 'ternary'; readonly cond: Node; readonly then: Node; readonly else: Node })
  | (Base & { readonly k: 'neg'; readonly operand: Node })
  | (Base & { readonly k: 'not'; readonly operand: Node })
  | (Base & { readonly k: 'arith'; readonly first: Node; readonly rest: readonly { readonly op: '+' | '-' | '*' | '/'; readonly operand: Node; readonly pos: number }[] })
  | (Base & { readonly k: 'logic'; readonly isAnd: boolean; readonly operands: readonly Node[] })
  | (Base & { readonly k: 'compare'; readonly left: Node; readonly op: CompareOp; readonly right: Node });

/** The names, earlier-line names and binding references the parser checks and suggests against. */
export interface ParseScope {
  /** Names defined by earlier lines, with their static types. */
  readonly names: ReadonlyMap<string, ExprType>;
  /** The same names in definition order (suggestion candidates). */
  readonly nameOrder: readonly string[];
  /** Distinct binding references used in the step, in order of first appearance (suggestion candidates). */
  readonly references: readonly string[];
}

const RESULT_TYPES: Readonly<Record<string, ExprType>> = {
  abs: 'number', round: 'number', min: 'number', max: 'number', sum: 'number', count: 'number', avg: 'number', days: 'number',
  join: 'text', date: 'date', if: 'any', 'string.Join': 'text',
};
/** The function names in the fixed order used for suggestions. */
export const FUNCTION_CATALOG: readonly string[] = ['abs', 'round', 'min', 'max', 'sum', 'count', 'avg', 'join', 'days', 'date', 'if'];
const EXCEL_SET: ReadonlySet<string> = new Set(['if', 'round', 'abs', 'min', 'max', 'sum']);
/** The closed set of methods, in the fixed order used for suggestions. */
export const METHODS: readonly string[] = ['Sum', 'Count', 'Average', 'Any', 'All', 'ToUpper', 'ToLower', 'Trim', 'ToString'];
const MATH_MEMBERS: readonly (readonly [string, string])[] = [['Abs', 'abs'], ['Round', 'round'], ['Min', 'min'], ['Max', 'max']];

/** True when the word is a function name (an own key of the result table; never inherited keys such as constructor). */
function isFunctionName(word: string): boolean {
  return Object.prototype.hasOwnProperty.call(RESULT_TYPES, word);
}

/**
 * True for words that cannot be names: keywords, Math, string, function names, and the Excel set in any letter case.
 * @param word The word.
 * @returns True when reserved.
 */
export function isReserved(word: string): boolean {
  return word === 'and' || word === 'or' || word === 'not' || word === 'true' || word === 'false' || word === 'Math' || word === 'string'
    || isFunctionName(word) || EXCEL_SET.has(toLowerAscii(word));
}

/** Resolves a written function name to its plain function: exact for plain names, any letter case for the Excel set; null when none. */
function resolveFunction(word: string): string | null {
  if (word !== 'string.Join' && isFunctionName(word)) return word;
  const lower = toLowerAscii(word);
  return EXCEL_SET.has(lower) ? lower : null;
}

/** True when the argument count is allowed for the function. */
function arityOk(fn: string, n: number): boolean {
  switch (fn) {
    case 'abs': case 'count': case 'date': return n === 1;
    case 'round': case 'sum': case 'avg': case 'days': return n === 2;
    case 'if': return n === 3;
    case 'min': case 'max': return n >= 2 && n <= 50;
    case 'join': return n >= 1 && n <= 50;
    case 'string.Join': return n >= 2 && n <= 51;
    default: return false;
  }
}

/** The wording of the allowed argument count. */
function arityText(fn: string): string {
  switch (fn) {
    case 'abs': case 'count': case 'date': return '1 argument';
    case 'round': case 'sum': case 'avg': case 'days': return '2 arguments';
    case 'if': return '3 arguments';
    case 'min': case 'max': return '2 to 50 arguments';
    case 'join': return '1 to 50 arguments';
    default: return '2 to 51 arguments';
  }
}

/** Describes a token for a message. */
function tokenName(t: Token): string {
  switch (t.kind) {
    case 'End': return 'the end of the expression';
    case 'Number': return `the number '${t.text}'`;
    case 'Text': return 'a text value';
    case 'Binding': return 'a {{...}} value';
    default: return `'${t.text}'`;
  }
}

/** The static type of a two-way choice: the common type when both branches agree and are known, otherwise any. */
function unify(a: ExprType, b: ExprType): ExprType {
  return a === b && a !== 'any' ? a : 'any';
}

/** The InvalidFormat failure for a ToString format that is not on the allow-list. */
function invalidFormat(position: number): ExprError {
  return new ExprError('InvalidFormat', {
    body: 'that ToString format is not allowed',
    suggestion: 'Use only the characters 0 # . and , (for example "0.00" or "#,##0.00"), or "yyyy-MM-dd" for a date.',
    position,
  });
}

/** The InvalidLambda failure for an aggregate used inside a lambda body. */
function aggregateInLambda(position: number): ExprError {
  return new ExprError('InvalidLambda', {
    body: 'a lambda body cannot contain Sum, Average, Any, All, sum or avg',
    suggestion: 'Calculate the inner value on an earlier line and use its name here.',
    position,
  });
}

/** The parser state for one expression. */
class Parser {
  private readonly tokens: readonly Token[];
  private readonly scope: ParseScope;
  private position = 0;
  private depth = 0;
  private lambdaParam: string | null = null;

  /**
   * Creates a parser over tokens.
   * @param tokens The tokens, ending with End.
   * @param scope The names and references in scope.
   */
  constructor(tokens: readonly Token[], scope: ParseScope) {
    this.tokens = tokens;
    this.scope = scope;
  }

  /** The token being looked at. */
  private cur(): Token {
    return this.tokens[this.position]!;
  }

  /** The token after the current one (End when none). */
  private next(): Token {
    return this.position + 1 < this.tokens.length ? this.tokens[this.position + 1]! : this.tokens[this.tokens.length - 1]!;
  }

  /** Counts one more level of nesting and refuses the 33rd. */
  private enter(): void {
    if (++this.depth > LIMITS.maxDepth) {
      throw new ExprError('TooDeep', { body: 'the expression is nested more than 32 levels deep', position: this.cur().pos });
    }
  }

  /** True when the current token is the identifier word (keywords and, or, not). */
  private isWord(word: string): boolean {
    return this.cur().kind === 'Identifier' && this.cur().text === word;
  }

  /** Builds the Syntax failure "expected X but found Y". */
  unexpected(found: Token, expected: string): ExprError {
    return new ExprError('Syntax', {
      body: `expected ${expected} but found ${tokenName(found)}`,
      suggestion: found.kind === 'Arrow' ? 'Use => only inside Sum, Average, Any or All, for example rows.Sum(r => r.Price).' : null,
      position: found.pos,
    });
  }

  /**
   * Parses the whole expression.
   * @returns The root node.
   * @remarks Steps: parse a ternary-level expression; require the End token (anything left is Syntax).
   */
  parseRoot(): Node {
    const root = this.parseTernary();
    if (this.cur().kind !== 'End') throw this.unexpected(this.cur(), 'the end of the expression');
    return root;
  }

  /**
   * Parses `or [ "?" ternary ":" ternary ]`, right associative, lowest precedence.
   * @remarks Steps: parse the condition; without a question mark return it; else enter a level, parse the then branch, require the colon, parse the else branch, leave the level.
   */
  private parseTernary(): Node {
    const cond = this.parseOr();
    if (this.cur().kind !== 'Question') return cond;
    const question = this.cur().pos;
    this.position++;
    this.enter();
    const then = this.parseTernary();
    if (this.cur().kind !== 'Colon') throw this.unexpected(this.cur(), "':' to finish 'condition ? a : b'");
    this.position++;
    const otherwise = this.parseTernary();
    this.depth--;
    return { k: 'ternary', cond, then, else: otherwise, pos: question, type: unify(then.type, otherwise.type) };
  }

  /** Parses `and { ("or" | "||") and }` as a flat chain. */
  private parseOr(): Node {
    const first = this.parseAnd();
    if (!(this.isWord('or') || this.cur().kind === 'OrOr')) return first;
    const operands: Node[] = [first];
    while (this.isWord('or') || this.cur().kind === 'OrOr') {
      this.position++;
      operands.push(this.parseAnd());
    }
    return { k: 'logic', isAnd: false, operands, pos: first.pos, type: 'bool' };
  }

  /** Parses `not { ("and" | "&&") not }` as a flat chain. */
  private parseAnd(): Node {
    const first = this.parseNot();
    if (!(this.isWord('and') || this.cur().kind === 'AndAnd')) return first;
    const operands: Node[] = [first];
    while (this.isWord('and') || this.cur().kind === 'AndAnd') {
      this.position++;
      operands.push(this.parseNot());
    }
    return { k: 'logic', isAnd: true, operands, pos: first.pos, type: 'bool' };
  }

  /** Parses `("not" | "!") not | comparison`; each prefix counts one level while its operand is parsed. */
  private parseNot(): Node {
    if (this.isWord('not') || this.cur().kind === 'Bang') {
      const pos = this.cur().pos;
      this.position++;
      this.enter();
      const operand = this.parseNot();
      this.depth--;
      return { k: 'not', operand, pos, type: 'bool' };
    }
    return this.parseComparison();
  }

  /** Parses `additive [ comparison-operator additive ]`; a second comparison operator is left over and fails as Syntax. */
  private parseComparison(): Node {
    const left = this.parseAdditive();
    let op: CompareOp;
    switch (this.cur().kind) {
      case 'EqEq': op = 'Eq'; break;
      case 'NotEq': op = 'Ne'; break;
      case 'Lt': op = 'Lt'; break;
      case 'Le': op = 'Le'; break;
      case 'Gt': op = 'Gt'; break;
      case 'Ge': op = 'Ge'; break;
      default: return left;
    }
    const pos = this.cur().pos;
    this.position++;
    const right = this.parseAdditive();
    return { k: 'compare', left, op, right, pos, type: 'bool' };
  }

  /** Parses `term { ("+" | "-") term }` as a flat left-to-right chain. */
  private parseAdditive(): Node {
    const first = this.parseTerm();
    const rest: { op: '+' | '-' | '*' | '/'; operand: Node; pos: number }[] = [];
    while (this.cur().kind === 'Plus' || this.cur().kind === 'Minus') {
      const op = this.cur().kind === 'Plus' ? '+' : '-';
      const pos = this.cur().pos;
      this.position++;
      rest.push({ op, operand: this.parseTerm(), pos });
    }
    return rest.length === 0 ? first : { k: 'arith', first, rest, pos: first.pos, type: 'number' };
  }

  /** Parses `unary { ("*" | "/") unary }` as a flat left-to-right chain. */
  private parseTerm(): Node {
    const first = this.parseUnary();
    const rest: { op: '+' | '-' | '*' | '/'; operand: Node; pos: number }[] = [];
    while (this.cur().kind === 'Star' || this.cur().kind === 'Slash') {
      const op = this.cur().kind === 'Star' ? '*' : '/';
      const pos = this.cur().pos;
      this.position++;
      rest.push({ op, operand: this.parseUnary(), pos });
    }
    return rest.length === 0 ? first : { k: 'arith', first, rest, pos: first.pos, type: 'number' };
  }

  /** Parses `"-" unary | postfix`; a prefix minus counts one level while its operand is parsed. */
  private parseUnary(): Node {
    if (this.cur().kind === 'Minus') {
      const pos = this.cur().pos;
      this.position++;
      this.enter();
      const operand = this.parseUnary();
      this.depth--;
      return { k: 'neg', operand, pos, type: 'number' };
    }
    return this.parsePostfix();
  }

  /**
   * Parses `primary { "." method "(" ... ")" | "[" INT "]" "." FIELD }`.
   * @remarks Steps: parse a primary; while a dot or an opening square bracket follows, parse the link and make it the new node; each link counts one level until the chain ends.
   */
  private parsePostfix(): Node {
    let node = this.parsePrimary();
    let links = 0;
    while (this.cur().kind === 'Dot' || this.cur().kind === 'LBracket') {
      this.enter();
      links++;
      node = this.cur().kind === 'Dot' ? this.parseMethod(node) : this.parseIndex(node);
    }
    this.depth -= links;
    return node;
  }

  /** Parses `"[" INT "]" "." FIELD` after a list expression (a row is only readable as list[n].Field). */
  private parseIndex(list: Node): Node {
    const open = this.cur();
    this.position++;
    if (this.cur().kind !== 'Number' || this.cur().text.includes('.')) throw this.unexpected(this.cur(), 'a whole row number such as [0]');
    if (this.cur().text.length > 4) throw new ExprError('Syntax', { body: 'a row number can be at most 9999', position: this.cur().pos });
    const index = parseInt(this.cur().text, 10);
    this.position++;
    if (this.cur().kind !== 'RBracket') throw this.unexpected(this.cur(), "']'");
    this.position++;
    if (this.cur().kind !== 'Dot' || this.next().kind !== 'Identifier') {
      throw new ExprError('Syntax', {
        body: 'a row of a list cannot be used on its own',
        suggestion: `Read one field of the row, for example list[${index}].Field.`,
        position: this.cur().pos,
      });
    }
    this.position++;
    const field = this.cur();
    this.position++;
    if (this.cur().kind === 'LParen') throw new ExprError('Syntax', { body: `'${field.text}' is a field, not a method`, position: field.pos });
    return { k: 'index', list, index, field: field.text, pos: open.pos, type: 'any' };
  }

  /**
   * Parses `"." method "(" args ")"` after a receiver, for the closed set of methods only.
   * @remarks Steps: require a method name; a name without brackets is Syntax; a name outside the closed set is UnknownMethod before any argument is read; Sum, Average, Any, All take one lambda (refused inside a lambda); Count, ToUpper, ToLower, Trim take none; ToString takes none or one allow-listed text-literal format.
   */
  private parseMethod(receiver: Node): Node {
    this.position++;
    if (this.cur().kind !== 'Identifier') throw this.unexpected(this.cur(), "a method name after '.'");
    const method = this.cur();
    this.position++;
    if (this.cur().kind !== 'LParen') {
      throw new ExprError('Syntax', {
        body: `'.${method.text}' is not a method call; fields can only be read as r.Field inside a lambda or as list[0].Field`,
        position: method.pos,
      });
    }
    if (!METHODS.includes(method.text)) {
      throw new ExprError('UnknownMethod', {
        body: `unknown method '${method.text}'`,
        suggestion: closest(method.text, METHODS.map((m): Candidate => ({ match: m, display: m }))),
        position: method.pos,
      });
    }
    const isLambdaMethod = method.text === 'Sum' || method.text === 'Average' || method.text === 'Any' || method.text === 'All';
    if (isLambdaMethod && this.lambdaParam !== null) throw aggregateInLambda(method.pos);
    this.position++;
    this.enter();
    const args: Node[] = [];
    let body: Node | null = null;
    if (isLambdaMethod) {
      body = this.parseLambda(method);
    } else if (this.cur().kind !== 'RParen') {
      args.push(this.parseTernary());
      while (this.cur().kind === 'Comma') {
        this.position++;
        args.push(this.parseTernary());
      }
    }
    if (this.cur().kind !== 'RParen') throw this.unexpected(this.cur(), "')'");
    this.position++;
    this.depth--;

    const maxArgs = method.text === 'ToString' ? 1 : 0;
    if (!isLambdaMethod && args.length > maxArgs) {
      throw new ExprError('WrongArguments', {
        body: `'${method.text}' expects ${maxArgs === 0 ? 'no arguments' : 'no argument or 1 argument'} but got ${args.length}`,
        position: method.pos,
      });
    }
    if (method.text === 'ToString' && args.length === 1) {
      const format = args[0]!;
      if (format.k !== 'text') throw new ExprError('WrongArguments', { body: "'ToString' needs a text literal format such as \"0.00\"", position: method.pos });
      if (parseFormat(format.value) === null) throw invalidFormat(format.pos);
    }
    const type: ExprType = method.text === 'Sum' || method.text === 'Count' || method.text === 'Average' ? 'number'
      : method.text === 'Any' || method.text === 'All' ? 'bool' : 'text';
    return { k: 'method', receiver, method: method.text, args, body, pos: method.pos, type };
  }

  /**
   * Parses the single lambda argument `name "=>" expression` of Sum, Average, Any or All.
   * @remarks Steps: no argument is WrongArguments; anything but identifier then => is InvalidLambda; the parameter may not be reserved or an earlier name; the body is ONE expression parsed with the parameter in scope (only as r.Field), one level of nesting.
   */
  private parseLambda(method: Token): Node {
    if (this.cur().kind === 'RParen') {
      throw new ExprError('WrongArguments', { body: `'${method.text}' expects 1 argument (a lambda such as r => r.Field) but got 0`, position: method.pos });
    }
    if (this.cur().kind !== 'Identifier' || this.next().kind !== 'Arrow') {
      throw new ExprError('InvalidLambda', {
        body: `'${method.text}' needs a lambda such as r => r.Field as its argument`,
        suggestion: 'Write the row name, then =>, then one expression, for example r => r.Price * r.Quantity.',
        position: this.cur().pos,
      });
    }
    const parameter = this.cur();
    if (isReserved(parameter.text) || this.scope.names.has(parameter.text)) {
      throw new ExprError('InvalidLambda', {
        body: `the lambda parameter '${parameter.text}' is a keyword, a function name or the name of an earlier line`,
        suggestion: 'Use a short new name such as r.',
        position: parameter.pos,
      });
    }
    this.position += 2;
    this.lambdaParam = parameter.text;
    this.enter();
    const body = this.parseTernary();
    this.depth--;
    this.lambdaParam = null;
    return body;
  }

  /** Parses a number, text, binding, bracketed expression, name or call. */
  private parsePrimary(): Node {
    const token = this.cur();
    switch (token.kind) {
      case 'Number': {
        this.position++;
        const n = parseDec(token.text, false);
        if (n === null) throw new ExprError('NumberOutOfRange', { body: 'the number is too large or too precise to hold exactly', position: token.pos });
        return { k: 'num', value: n, pos: token.pos, type: 'number' };
      }
      case 'Text':
        this.position++;
        return { k: 'text', value: token.text, pos: token.pos, type: 'text' };
      case 'Binding':
        this.position++;
        return { k: 'binding', ref: token.text, pos: token.pos, type: 'any' };
      case 'LParen': {
        this.position++;
        this.enter();
        const inner = this.parseTernary();
        if (this.cur().kind !== 'RParen') throw this.unexpected(this.cur(), "')'");
        this.position++;
        this.depth--;
        return inner;
      }
      case 'Identifier':
        return this.parseIdentifier(token);
      default:
        throw this.unexpected(token, 'a value');
    }
  }

  /**
   * Parses an identifier: true, false, Math.X, string.Join, the lambda row, a call, or a name of an earlier line.
   * @remarks Steps: true/false literals; and/or/not here are Syntax; Math and string go to their member parsers; the lambda parameter goes to the row-field rule; identifier then => is an out-of-place lambda; a following ( is a call; otherwise the name must be defined earlier (UnknownName with a suggestion).
   */
  private parseIdentifier(token: Token): Node {
    const word = token.text;
    this.position++;
    if (word === 'true' || word === 'false') return { k: 'bool', value: word === 'true', pos: token.pos, type: 'bool' };
    if (word === 'and' || word === 'or' || word === 'not') throw this.unexpected(token, 'a value');
    if (word === 'Math') return this.parseMath(token);
    if (word === 'string') return this.parseStringStatic(token);
    if (this.lambdaParam === word) return this.parseRowField(token);
    if (this.cur().kind === 'Arrow') {
      throw new ExprError('InvalidLambda', {
        body: 'a lambda (=>) is only allowed as the argument of Sum, Average, Any or All',
        suggestion: 'For example rows.Sum(r => r.Price).',
        position: token.pos,
      });
    }
    if (this.cur().kind === 'LParen') return this.parseCall(token);
    if (resolveFunction(word) !== null) {
      throw new ExprError('UnknownName', { detail: word, body: `unknown name '${word}'`, suggestion: `'${word}' is a function; call it like ${word}(...).`, position: token.pos });
    }
    const type = this.scope.names.get(word);
    if (type === undefined) {
      const candidates: Candidate[] = [];
      for (const n of this.scope.nameOrder) candidates.push({ match: n, display: n });
      for (const f of FUNCTION_CATALOG) candidates.push({ match: f, display: f + '(...)' });
      for (const r of this.scope.references) candidates.push({ match: r.slice(r.lastIndexOf('.') + 1), display: '{{' + r + '}}' });
      throw new ExprError('UnknownName', { detail: word, body: `unknown name '${word}'`, suggestion: closest(word, candidates), position: token.pos });
    }
    return { k: 'name', name: word, pos: token.pos, type };
  }

  /** Parses `r.Field`, the only way the lambda parameter may be used; anything that follows directly is InvalidLambda. */
  private parseRowField(token: Token): Node {
    if (this.cur().kind !== 'Dot') {
      throw new ExprError('InvalidLambda', {
        body: `'${token.text}' is a row and cannot be used on its own; read a field as ${token.text}.Field`,
        position: token.pos,
      });
    }
    this.position++;
    if (this.cur().kind !== 'Identifier') throw this.unexpected(this.cur(), 'a field name after \'.\'');
    const field = this.cur();
    this.position++;
    if (this.cur().kind === 'Dot' || this.cur().kind === 'LParen' || this.cur().kind === 'LBracket') {
      throw new ExprError('InvalidLambda', {
        body: `'${token.text}.${field.text}' must be used as a plain field; nothing may follow it directly`,
        suggestion: this.cur().kind === 'Dot' ? `To call a method on a field, wrap it in brackets, for example (${token.text}.${field.text}).Trim().` : null,
        position: token.pos,
      });
    }
    return { k: 'rowfield', field: field.text, pos: token.pos, type: 'any' };
  }

  /** Parses `Math.Abs | Round | Min | Max "(" args ")"`; any other member is UnknownFunction with a suggestion. */
  private parseMath(token: Token): Node {
    if (this.cur().kind !== 'Dot') throw new ExprError('Syntax', { body: "'Math' must be followed by a member, for example Math.Abs(x)", position: token.pos });
    this.position++;
    if (this.cur().kind !== 'Identifier') throw this.unexpected(this.cur(), 'a Math member such as Abs');
    const member = this.cur();
    this.position++;
    const map = MATH_MEMBERS.find((m) => m[0] === member.text);
    if (map === undefined) {
      throw new ExprError('UnknownFunction', {
        body: `unknown function 'Math.${member.text}'`,
        suggestion: closest(member.text, MATH_MEMBERS.map((m): Candidate => ({ match: m[0], display: 'Math.' + m[0] }))),
        position: token.pos,
      });
    }
    if (this.cur().kind !== 'LParen') throw this.unexpected(this.cur(), `'(' after Math.${member.text}`);
    return this.parseCallArguments(map[1], 'Math.' + member.text, token.pos);
  }

  /** Parses `string.Join "(" separator, a, b, ... ")"`; any other member is UnknownFunction. */
  private parseStringStatic(token: Token): Node {
    if (this.cur().kind !== 'Dot') throw new ExprError('Syntax', { body: "'string' must be followed by .Join(separator, a, b, ...)", position: token.pos });
    this.position++;
    if (this.cur().kind !== 'Identifier') throw this.unexpected(this.cur(), "Join after 'string.'");
    const member = this.cur();
    this.position++;
    if (member.text !== 'Join') {
      throw new ExprError('UnknownFunction', {
        body: `unknown function 'string.${member.text}'`,
        suggestion: closest(member.text, [{ match: 'Join', display: 'string.Join' }]),
        position: token.pos,
      });
    }
    if (this.cur().kind !== 'LParen') throw this.unexpected(this.cur(), "'(' after string.Join");
    return this.parseCallArguments('string.Join', 'string.Join', token.pos);
  }

  /** Parses a call to a plain or Excel-style function; an unknown name is UnknownFunction before any argument is read; sum and avg inside a lambda are refused. */
  private parseCall(token: Token): Node {
    const fn = resolveFunction(token.text);
    if (fn === null) {
      throw new ExprError('UnknownFunction', {
        detail: token.text,
        body: `unknown function '${token.text}'`,
        suggestion: closest(token.text, FUNCTION_CATALOG.map((f): Candidate => ({ match: f, display: f }))),
        position: token.pos,
      });
    }
    if (this.lambdaParam !== null && (fn === 'sum' || fn === 'avg')) throw aggregateInLambda(token.pos);
    return this.parseCallArguments(fn, token.text, token.pos);
  }

  /**
   * Parses a call's argument list (the current token is the opening bracket) and checks the argument rules.
   * @remarks Steps: enter a level; parse comma-separated expressions to the closing bracket; check the count (and that sum/avg get a text-literal field) after the bracket, else WrongArguments; if(c, a, b) becomes the ternary node.
   */
  private parseCallArguments(fn: string, written: string, position: number): Node {
    this.position++;
    this.enter();
    const args: Node[] = [];
    if (this.cur().kind !== 'RParen') {
      args.push(this.parseTernary());
      while (this.cur().kind === 'Comma') {
        this.position++;
        args.push(this.parseTernary());
      }
    }
    if (this.cur().kind !== 'RParen') throw this.unexpected(this.cur(), "',' or ')'");
    this.position++;
    this.depth--;
    if (!arityOk(fn, args.length)) {
      throw new ExprError('WrongArguments', { detail: written, body: `'${written}' expects ${arityText(fn)} but got ${args.length}`, position });
    }
    if ((fn === 'sum' || fn === 'avg') && args[1]!.k !== 'text') {
      throw new ExprError('WrongArguments', {
        detail: written,
        body: `'${written}' needs a text literal such as "Field" as its second argument`,
        suggestion: 'To add a computed value per row use list.Sum(r => r.Field * 2).',
        position,
      });
    }
    if (fn === 'if') {
      return { k: 'ternary', cond: args[0]!, then: args[1]!, else: args[2]!, pos: position, type: unify(args[1]!.type, args[2]!.type) };
    }
    return { k: 'call', fn, args, pos: position, type: RESULT_TYPES[fn]! };
  }
}

/**
 * Parses one tokenized expression into a tree.
 * @param tokens The tokens, ending with End.
 * @param scope The names defined by earlier lines and the references used in the step.
 * @returns The root node.
 * @throws ExprError Syntax, TooDeep, UnknownName, UnknownFunction, UnknownMethod, InvalidLambda, InvalidFormat, WrongArguments or NumberOutOfRange.
 */
export function parseTokens(tokens: readonly Token[], scope: ParseScope): Node {
  return new Parser(tokens, scope).parseRoot();
}
