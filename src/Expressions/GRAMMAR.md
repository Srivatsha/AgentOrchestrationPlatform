<!-- File: GRAMMAR.md. The specification of the Calculate expression language (build-calculate-step). The C# engine (src/Expressions) and the TypeScript port in
     Workflow Studio both implement exactly this, and both run test-vectors/expression-vectors.json. If this document and the vectors disagree, fix the one that is wrong
     and tell the other side. -->

# Calculate expression language

A Calculate step has one property, **Values to calculate**: one definition per line, written `name = expression`. A later line can use an earlier name. The step
outputs an object of the named values, readable by later steps as `{{nodes.<id>.output.<name>}}`.

The engine is pure and deterministic (no clock, no I/O, no reflection, no dynamic code, no loops or recursion in the language). It never throws for bad input: a
failure is a typed result naming the **line number** and a **reason code**. It never puts a value into a message or a log.

## 1. Lines

- The text is split on `\n`; a trailing `\r` is removed from each line. Line numbers are the physical line numbers (1-based), blank lines included.
- A **blank line** (only spaces and tabs) is ignored.
- A definition is `name = expression`. The split is at the **first** `=` on the line. Spaces and tabs around the name and around the expression are ignored.
- **name**: 1 to 64 characters, ASCII letters, digits and `_`, not starting with a digit, case-sensitive. A name may not be a reserved word (`and or not true false`)
  or a function name (`abs round min max sum count avg join days date`). Otherwise `InvalidName`. Any other character (including Unicode letters and a byte order mark)
  makes the name invalid.
- A name defined twice is `DuplicateName` (reported on the second line).
- A line with no `=` is `Syntax`. An empty expression is `Syntax`.
- At most **50 non-blank lines**. The 51st non-blank line is `TooManyLines` (reported on that line; checking stops there).
- A line's result must be a number, text, yes/no or date. A list is not a value (`TypeMismatch`).

## 2. Tokens (one expression)

The whole expression is tokenized **before** parsing, so a bad character is reported even when a syntax error comes earlier in the text.

| Token | Rule |
| --- | --- |
| whitespace | space (U+0020) and tab (U+0009) only. Every other whitespace character is `InvalidCharacter`. |
| number | ASCII digits, optionally `.` and one or more ASCII digits: `12`, `0.10`, `007`. No sign (minus is an operator), no leading `.`, no trailing `.` (`Syntax`), no exponent, no `_`, no thousands separator. A digit run followed by a letter or `_` is `Syntax`. |
| text | `"` ... `"`. Only the escapes `\"` and `\\` exist; any other escape, or a missing closing quote, is `Syntax`. Control characters (below U+0020, U+007F) inside are `InvalidCharacter`. Any other character, including Unicode, is allowed inside text. Text is a value: `{{` inside it is not a binding. |
| identifier | ASCII letter or `_`, then ASCII letters, digits, `_`. Case-sensitive. |
| binding | `{{` reference `}}` as ONE token. The reference is the text between the braces with spaces and tabs trimmed; 1 to 500 characters; it may not contain `{`, `}` or control characters. A missing `}}`, an empty reference or a `}` alone is `Syntax`. A single `{` is `InvalidCharacter`. The engine never looks inside a reference; the caller resolves it. |
| operators | `+ - * / ( ) ,` and `== != < <= > >=`. |

**Anything else is `InvalidCharacter`.** That includes a lone `=`, a lone `!`, `& | % ^ . ; : [ ] ' # $ ~ ? @ \` and every non-ASCII character outside a text literal.
**Decision (reject, not accept):** Unicode digits (Arabic-Indic, fullwidth), the minus sign U+2212, en/em dashes, `×`, `÷`, fullwidth operators and brackets,
non-breaking and zero-width spaces and lookalike letters (for example Cyrillic `a`) are all `InvalidCharacter`. There is no normalization.

## 3. Grammar and precedence

```
line     = name "=" expr
expr     = or
or       = and { "or" and }
and      = not { "and" not }
not      = "not" not | comparison
comparison = additive [ ( "==" | "!=" | "<" | "<=" | ">" | ">=" ) additive ]
additive = term { ( "+" | "-" ) term }
term     = unary { ( "*" | "/" ) unary }
unary    = "-" unary | primary
primary  = NUMBER | TEXT | "true" | "false" | BINDING | NAME
         | FUNCTION "(" [ expr { "," expr } ] ")" | "(" expr ")"
```

Lowest to highest binding: `or`, `and`, `not`, comparison, `+ -`, `* /`, prefix `-`, primary. `+ - * /` and `and`/`or` are left-associative. A comparison is **not**
chainable: `1 < 2 < 3` is `Syntax`. There is no unary plus. `and`, `or`, `not` are keywords (a keyword where an operand is expected is `Syntax`). `true` and `false` are the
yes/no literals (the Console shows them as yes/no). An identifier followed by `(` (spaces allowed) is a call; otherwise it is a name.

- A name must be defined on an **earlier** line, else `UnknownName` (so forward and self references fail). A function name used without `(` is `UnknownName`.
- A call to an unknown function is `UnknownFunction` (reported as soon as the name and `(` are seen, before the arguments are parsed). Function names are lower-case.
- Argument counts are checked when the closing `)` is reached: wrong count is `WrongArguments`.

**Nesting depth (maximum 32).** Each `(` (grouping or call) adds 1 while it is open, and each prefix `-` or `not` adds 1 for its operand. Chains of binary operators add no depth.
A 33rd level is `TooDeep`. The parser guards recursion with an explicit counter; it never relies on the thread stack.

## 4. Types and coercion

Types: **number** (exact decimal), **text**, **bool**, **date** (a UTC instant, millisecond precision), **list** (rows of named scalar values; only a binding supplies one).

There is **no implicit conversion**. Text is never a number, and a number is never text, in arithmetic or in comparison. `join` renders values as text (below).

Binding values (JSON from a node output, the run input or an asset), as the caller converts them:

| JSON | Engine value |
| --- | --- |
| number | number (exact; more than 28 significant digits or beyond range is `NumberOutOfRange`) |
| string | **text** (never parsed, never auto-converted to a number or a date) |
| true / false | bool |
| array of objects | list. Row fields that are numbers, strings or booleans become row values; null and nested fields are left out (using one is `MissingValue`). More than 10,000 rows is `ListTooLarge`. |
| null, or no value | missing: `MissingValue` when the line uses it |
| object, or an array holding a non-object | `TypeMismatch` when used |

A binding is a **value, never re-parsed**: text such as `1 + 2` or `{{nodes.b.output.z}}` stays that text.

### Numbers

- Exact decimal. A number has at most 28 significant digits and at most 28 digits after the point (trailing fractional zeros ignored). `+ - *` are exact; a result that
  does not fit is `Overflow` (never silently rounded). A literal or bound number that does not fit is `NumberOutOfRange`.
- **Division** is the one inexact operation: the quotient is rounded **half away from zero to 10 decimal places**. Division by zero is `DivisionByZero`.
- **round(x, digits)** rounds **half away from zero** (`round(2.5, 0)` = 3, `round(-2.5, 0)` = -3, `round(1.005, 2)` = 1.01). `digits` must be a whole number from 0 to 10, else `InvalidArgument`.
- **Canonical text** of a number (used in vectors, `join` and JSON output): plain digits, a leading `-` when negative, a `.` only when there is a fraction, **no trailing zeros**,
  zero is `0`, never `-0`, never an exponent.

### Dates

ISO 8601, UTC. Accepted forms only:

- `yyyy-MM-dd` (midnight UTC)
- `yyyy-MM-ddTHH:mm:ss`, then optionally `.f`, `.ff` or `.fff` (1 to 3 digits), then `Z` or `+HH:mm` or `-HH:mm` (offset hours 00-23, minutes 00-59; applied and converted to UTC).

Upper-case `T` and `Z`, ASCII digits, no spaces. A date-time **without** `Z` or an offset is invalid (it would not be UTC). Impossible dates (`2026-02-30`), hour 24, second 60 and
years outside 0001-9999 (after applying the offset) are invalid. A date value is made with `date("...")`. Canonical text of a date: `yyyy-MM-ddTHH:mm:ss`, then `.` and the
milliseconds with trailing zeros trimmed only when they are not zero, then `Z` (for example `2026-01-31T00:00:00Z`, `2026-01-31T10:20:30.5Z`).

### Comparison rules (the one definition, `ValueComparer`)

Used by `== != < <= > >=` and by the Decision step when it compares two values.

| Left, right | Rule |
| --- | --- |
| number, number | numerically (so `1 == 1.0`) |
| text, text | ordinal by UTF-16 code unit, **case-sensitive** (`"B" < "a"`). (The Decision step asks for ordinal ignore-case, because its Equals has always been case-insensitive.) |
| bool, bool | only `==` and `!=`; `<` etc. are `TypeMismatch` |
| date, date | by instant |
| date, text (either order) | the text is parsed as an ISO date; if it is not one, `TypeMismatch` |
| number, text | `TypeMismatch` (the Decision step may ask for numeric-text coercion: the text must be a plain decimal number) |
| anything else, including lists | `TypeMismatch` |

## 5. Functions

| Function | Arguments | Result | Rules |
| --- | --- | --- | --- |
| `abs(x)` | 1 number | number | |
| `round(x, digits)` | 2 numbers | number | half away from zero; digits a whole number 0 to 10 (`InvalidArgument`) |
| `min(a, b, ...)`, `max(a, b, ...)` | 2 to 50 numbers | number | numbers only |
| `sum(list, "Field")` | a list, a text **literal** | number | adds the field of each row. The field name is case-sensitive and must be a literal (`WrongArguments` otherwise). A row without the field is `MissingValue`; a non-number field is `TypeMismatch`. An empty list gives 0. |
| `count(list)` | a list | number | the number of rows (0 for an empty list) |
| `avg(list, "Field")` | a list, a text literal | number | `sum / count`, divided with the division rule. An empty list is `EmptyList`. |
| `join(a, b, ...)` | 1 to 50 values (not lists) | text | text join: renders each value as canonical text (text as is, numbers canonical, `true`/`false`, dates canonical) and concatenates. **There is no `&` and `+` never joins text.** The result may be at most 65,536 characters (`TextTooLong`). |
| `days(a, b)` | 2 dates, or ISO date text | number | whole days from `a` to `b`, `(b - a)` truncated toward zero (negative when `b` is earlier). Text that is not an ISO date is `InvalidDate`; other types `TypeMismatch`. |
| `date(x)` | 1 text (or a date) | date | parses ISO 8601 (above); invalid is `InvalidDate`; other types `TypeMismatch` |

`sum`, `count` and `avg` take their list from a binding (the only source of lists). A list in any other position (arithmetic, comparison, `join`, a line's result) is `TypeMismatch`.

## 6. Evaluation order and errors

1. **Parse everything first.** All lines are parsed (names, functions, arguments, limits, tokens) before any line is evaluated. If any line has a parse-time error, the failure is the
   error on the **first such line** and nothing is evaluated. Within one line, tokenizing errors come before parsing errors, and parsing is left to right (the first problem found wins).
2. **Then evaluate in line order.** The failure is the first runtime error by line.
3. Within an expression, operands are evaluated **left to right**, and type checks happen **after** both operands are evaluated (so `"a" + 1/0` is `DivisionByZero`). `and` and `or`
   **short-circuit**: the left operand must be bool (`TypeMismatch` otherwise); `false and x` and `true or x` do not evaluate `x` (so `false and 1/0 > 1` is `false` and a binding in
   the skipped operand is never read). The right operand, when evaluated, must be bool.
4. A binding is read when evaluated: absent is `MissingValue`; a caller may also give a binding a failed state with a reason code, which is reported as that code.

### Reason codes

All failures are Validation failures: never retried, and they follow the step's On error line when it has one.

| Code | Meaning |
| --- | --- |
| `InvalidCharacter` | a character or token the grammar does not allow |
| `Syntax` | not valid by the grammar (no `=`, empty expression, brackets, stray token, bad escape, unterminated text or binding) |
| `InvalidName` | the name is not allowed |
| `DuplicateName` | a name is defined twice |
| `UnknownName` | uses a name no earlier line defines |
| `UnknownFunction` | calls a function that does not exist |
| `WrongArguments` | wrong argument count, or a non-literal field name |
| `NumberOutOfRange` | a number literal or bound number that does not fit exactly |
| `InvalidDate` | not an accepted ISO 8601 date |
| `InvalidArgument` | `round` digits outside 0 to 10 or not whole |
| `MissingValue` | a binding or row field has no value |
| `TypeMismatch` | operands of types that cannot be combined |
| `DivisionByZero` | divide by zero |
| `Overflow` | a result that does not fit exactly |
| `EmptyList` | `avg` of no rows |
| `ExpressionTooLong` | expression over 2,000 characters |
| `TooManyLines` | more than 50 non-blank lines |
| `TooDeep` | nesting over 32 |
| `ListTooLarge` | a list of more than 10,000 rows |
| `TextTooLong` | a text value over 65,536 characters |
| `TooMuchWork` | more than 1,000,000 list rows read by `sum`/`avg` in one evaluation |

The message is `Line <n> (<name>) <plain reason>.` (the name is omitted when unreadable) and may name an authored identifier (a function name, a name, a binding reference),
never a value.

## 7. Limits

| Limit | Value | Code |
| --- | --- | --- |
| Expression length (text after `=`, trimmed) | 2,000 characters | `ExpressionTooLong` |
| Non-blank lines per step | 50 | `TooManyLines` |
| Nesting depth | 32 | `TooDeep` |
| Rows in a list | 10,000 | `ListTooLarge` |
| Name length | 64 | `InvalidName` |
| Binding reference length | 500 | `Syntax` |
| Text value length | 65,536 | `TextTooLong` |
| List rows read by `sum`/`avg` per evaluation | 1,000,000 | `TooMuchWork` |
| Number | 28 significant digits, 28 decimals | `NumberOutOfRange` / `Overflow` |
| Result object | the step output cap (applied by the Runner, not the engine) | |

## 8. Static check (live check, promotion)

`Validate`/`Parse` reports one entry per non-blank line: `line`, `name` (null when the name part is unreadable), `type` and `error`. It is the parse-time part of section 6 only:
no value is computed, so `1 / 0`, `"a" + 1` and `round(1, 99)` are **not** static errors.

- A line with an error keeps its name defined (type `any`) so later lines do not report a cascading `UnknownName`; the entry has `type` null.
- Inferred `type`: number literal, `+ - * /`, prefix `-`, `abs round min max sum count avg days` give `number`; text literal and `join` give `text`; `true`/`false`, comparisons,
  `and or not` give `bool`; `date` gives `date`; a lone binding (or a name or brackets around one) gives `any`; a name gives its line's type.
- Names are reported when the name part is a valid name, even if the line has another error; `InvalidName`, a missing `=` and `TooManyLines` have a null name.

## 9. Test vector file

`src/Expressions/test-vectors/expression-vectors.json` is an array of vectors. Both languages load it; decimals and dates are strings so they agree exactly.

```jsonc
{ "name": "...", "lines": [ ... ], "bindings": { ... }, "expected": { ... } }                  // evaluate (default)
{ "name": "...", "kind": "validate", "lines": [ ... ], "expected": { "lines": [ ... ] } }      // static check
```

- **lines**: physical lines (the text is the lines joined with `\n`; line number = index + 1). An item is a string, or a **generator**:
  - `{"concat": [part, ...]}`: one line made by concatenating parts; a part is a string or `{"repeat": "<unit>", "count": N}` (the unit repeated N times);
  - `{"lines": {"count": N, "template": "v{i} = {i}"}}`: N lines, with `{i}` replaced by 1..N.
  Generators are used for the limit vectors (2,000-character expressions, 50/51 lines, depth, text and list sizes) to keep the file small.
- **bindings**: reference text (trimmed, as between the braces) to a typed value. A reference that is absent is a missing value. A typed value is one of:
  - `{"type":"number","value":"12.50"}`; `{"type":"text","value":"..."}`; `{"type":"bool","value":true}`;
  - `{"type":"text","repeat":N,"unit":"a"}`: text made of the unit repeated N times;
  - `{"type":"list","value":[ {"Field": <typed scalar>, ...}, ... ]}`, or `{"type":"list","repeat":N,"row":{...}}`: N identical rows;
  - `{"error":"<ReasonCode>"}`: a binding that failed with that code (used where the caller could not turn the value into one).
  Bound values are never dates (a date binding is JSON text; use `date()`).
- **expected** (evaluate): either
  - `{"values": {"name": {"type":"number|text|bool|date","value":"..."}, ...}}`: every value, **in line order** (bool `value` is a JSON boolean; all others strings, canonical text); or
  - `{"error": {"line": n, "code": "Code"}}`: the failure (first error, by the rules in section 6); or
  - for generated input, `{"count": N, "samples": {"name": {typed value}}, "lengths": {"name": textLength}}`: the number of values and spot checks.
- **expected** (validate): `{"lines": [ {"line": n, "name": "x"|null, "type": "number|text|bool|date|any"|null, "error": "Code"|null}, ... ]}`, one entry per non-blank line in order.
