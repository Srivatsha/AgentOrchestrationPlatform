<!-- File: GRAMMAR.md. The specification of the Calculate expression language (build-calculate-step). The C# engine (src/Expressions) and the TypeScript port in
     Workflow Studio both implement exactly this, and both run test-vectors/expression-vectors.json. If this document and the vectors disagree, fix the one that is wrong
     and tell the other side. -->

# Calculate expression language

A Calculate step has one property, **Values to calculate**: one definition per line, written `name = expression`. A later line can use an earlier name. The step
outputs an object of the named values, readable by later steps as `{{nodes.<id>.output.<name>}}`.

The engine is pure and deterministic (no clock, no I/O, no reflection, no dynamic code, no loops or recursion in the language). It never throws for bad input: a
failure is a typed result naming the **line number**, the **column**, a **reason code**, a plain **message** and, when obvious, a **suggestion** (section 10 to 12). It never
puts a value into a message or a log.

**Revision 2026-11-29 (owner scope).** The plain forms are unchanged. Extra accepted syntax is added on the same safe engine: `&& || !` and the ternary `c ? a : b`,
`Math.Abs/Round/Min/Max`, Excel-style `IF ROUND ABS MIN MAX SUM`, LINQ-style row lambdas (`rows.Sum(r => r.Field)`, `Count() Average Any All`), `list[0].Field`, text methods
(`ToUpper ToLower Trim ToString`), `string.Join`, and actionable failures (column, suggestion). Everything is a fixed, known function or method: there is no reflection, dynamic
dispatch, file, network, loop or user code. Anything that is not on the fixed lists is a typed failure.

## 1. Lines

- The text is split on `\n`; a trailing `\r` is removed from each line. Line numbers are the physical line numbers (1-based), blank lines included.
- A **blank line** (only spaces and tabs) is ignored.
- A definition is `name = expression`. The split is at the **first** `=` on the line. Spaces and tabs around the name and around the expression are ignored.
- **name**: 1 to 64 characters, ASCII letters, digits and `_`, not starting with a digit, case-sensitive. A name may not be a reserved word (`and or not true false Math string`),
  a function name (`abs round min max sum count avg join days date if`, exact case), or the **Excel set** (`if round abs min max sum`) in **any** letter case (`If`, `SUM`).
  Otherwise `InvalidName`. (`Count`, `Avg` and `Join` are not reserved: only the exact lower-case words are.) Any other character (including Unicode letters and a byte order mark)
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
| text | `"` ... `"`. Only the escapes `\"` and `\\` exist; any other escape, or a missing closing quote, is `Syntax`. Control characters (below U+0020, U+007F) inside are `InvalidCharacter`, and so is a **lone UTF-16 surrogate** (a high surrogate U+D800 to U+DBFF not directly followed by a low one, or a low surrogate U+DC00 to U+DFFF not directly preceded by a high one; the message is `character 'U+D800' is not allowed inside text` and the column is that character). A valid surrogate pair (an emoji) is kept as one character pair. Any other character, including Unicode, is allowed inside text, so a text value is always well-formed Unicode and the C# and TypeScript engines write it identically. Text is a value: `{{` inside it is not a binding. |
| identifier | ASCII letter or `_`, then ASCII letters, digits, `_`. Case-sensitive. |
| binding | `{{` reference `}}` as ONE token. The reference is the text between the braces with spaces and tabs trimmed; 1 to 500 characters; it may not contain `{`, `}` or control characters. A missing `}}`, an empty reference or a `}` alone is `Syntax`. A single `{` is `InvalidCharacter`. The engine never looks inside a reference; the caller resolves it. |
| operators | `+ - * / ( ) ,` `== != < <= > >=` and (since 2026-11-29) `. [ ] ? : && \|\| ! =>`. Two-character operators are read first (`==`, `=>`, `!=`, `<=`, `>=`, `&&`, `\|\|`), so `!x` is `!` and `!=` is not-equal. |

**Anything else is `InvalidCharacter`.** That includes a lone `=` (the failure suggests `==`), a lone `&` or `|` (suggests `&&`/`||`), `% ^ ; ' # $ ~ @ \` and every non-ASCII
character outside a text literal.
**Decision (reject, not accept):** Unicode digits (Arabic-Indic, fullwidth), the minus sign U+2212, en/em dashes, `×`, `÷`, fullwidth operators and brackets,
non-breaking and zero-width spaces and lookalike letters (for example Cyrillic `a`) are all `InvalidCharacter`. There is no normalization.
Every token records its **position** (0-based, UTF-16 units, from the first character of the trimmed expression) for the column rules in section 12.

## 3. Grammar and precedence

```
line       = name "=" expr
expr       = ternary
ternary    = or [ "?" ternary ":" ternary ]                      (right associative, lowest precedence)
or         = and { ( "or" | "||" ) and }
and        = not { ( "and" | "&&" ) not }
not        = ( "not" | "!" ) not | comparison
comparison = additive [ ( "==" | "!=" | "<" | "<=" | ">" | ">=" ) additive ]
additive   = term { ( "+" | "-" ) term }
term       = unary { ( "*" | "/" ) unary }
unary      = "-" unary | postfix
postfix    = primary { "." METHOD "(" [ args ] ")" | "[" INT "]" "." FIELD }
primary    = NUMBER | TEXT | "true" | "false" | BINDING | NAME
           | FUNCTION "(" [ expr { "," expr } ] ")"               (plain and Excel-style functions)
           | "Math" "." ( "Abs" | "Round" | "Min" | "Max" ) "(" args ")"
           | "string" "." "Join" "(" args ")"
           | ROW "." FIELD                                         (only inside a lambda body, ROW is the lambda parameter)
           | "(" expr ")"
lambda     = IDENT "=>" expr                                        (only as the single argument of Sum, Average, Any, All)
```

Lowest to highest binding: ternary, `or`/`||`, `and`/`&&`, `not`/`!`, comparison, `+ -`, `* /`, prefix `-`, postfix, primary. `+ - * /` and `and`/`or` (either spelling, mixed freely) are
left-associative; the ternary is right associative (`a ? b : c ? d : e` is `a ? b : (c ? d : e)`). A comparison is **not** chainable: `1 < 2 < 3` is `Syntax`. There is no unary plus.
`!` and `not` bind looser than comparison, as before: `!1 == 2` is `!(1 == 2)`. `and`, `or`, `not` are keywords (a keyword where an operand is expected is `Syntax`). `true` and `false`
are the yes/no literals (the Console shows them as yes/no). An identifier followed by `(` (spaces allowed) is a call; otherwise it is a name.

- A name must be defined on an **earlier** line, else `UnknownName` (so forward and self references fail). A function name used without `(` is `UnknownName` (with a suggestion).
- A call to an unknown function is `UnknownFunction` (reported as soon as the name and `(` are seen, before the arguments are parsed). Plain function names are lower-case and
  case-sensitive; the Excel set (`if round abs min max sum`) is accepted in any letter case.
- Argument counts are checked when the closing `)` is reached: wrong count is `WrongArguments`.
- The ternary and `IF(c, a, b)` give the same node: **only the chosen branch is evaluated** (so `true ? 1 : 1/0` is 1 and a binding in the unchosen branch is never read); both branches
  are still parsed and checked. The condition must be bool (`TypeMismatch`).

**Nesting depth (maximum 32).** The parser guards recursion with an explicit counter; it never relies on the thread stack. Each of these adds 1 while it is open: a `(` (grouping
or call, `Math.X(`, `string.Join(`, `IF(`), a prefix `-`, `not` or `!` (for its operand), a ternary `?` (until the whole ternary ends, so a chain `a ? 1 : b ? 2 : c ...` adds 1 per link),
a method argument list, a lambda body, and each **postfix link** (`.Method(...)` or `[n].Field`) for the rest of its chain (so `x.Trim().Trim()` counts 2 links). Chains of binary
operators add nothing. A 33rd level is `TooDeep` (the position is the token being read when the counter passed 32).
Example: `{{rows}}.Sum(r => ((r.A)))` is 1 (link) + 1 (argument list) + 1 (lambda) + 2 (brackets) = 5 levels deep at `r.A`.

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
- **Number text rules (one definition, used for literals and for bound JSON numbers; security review S2).** The parser is linear in the text and refuses before doing any big-number work:
  1. The raw text is at most **400 characters** (a longer number is `NumberOutOfRange`, whatever its digits).
  2. Shape: JSON numbers may have a leading `-`, grammar literals may not; digits, optionally `.` and at least one digit, and (JSON only) `e`/`E`, an optional sign and 1 to 5 exponent digits (more exponent digits than 5 are not part of the number, so the text does not end and the number is refused).
  3. A positive exponent above 60 is refused; a negative exponent with (fraction digits + exponent size) above 400 is refused (both even for zero).
  4. Leading zeros of the digit string are dropped (a number whose digits are all zero is `0`); the scale is (fraction digits - exponent); while the scale is above 0, trailing zeros are dropped and the scale lowered; a negative scale appends zeros.
  5. More than **28 significant digits** after that, or a scale above 28, is `NumberOutOfRange`. So `1.` followed by 398 zeros is 1, `0.` followed by 398 zeros is 0, `10000000000000000000000000000E-1` is 10^27, and `1.5E-30` is out of range.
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

﻿| `if(c, a, b)` | bool, any, any | the chosen branch | Excel style, see 5.1. Only the chosen branch is evaluated; the same node as the ternary. |

`sum`, `count` and `avg` take their list from a binding (the only source of lists). A list in any other position (arithmetic, comparison, `join`, a line's result) is `TypeMismatch`
(when the list is a binding the message says so and suggests `.Sum(...)`, `.Count()` or `[0].Field`, see section 10).

### 5.1 Aliases (extra accepted syntax; the plain forms stay)

| Alias | Same as | Rules |
| --- | --- | --- |
| `a && b`, `a \|\| b`, `!a` | `a and b`, `a or b`, `not a` | the same nodes: short-circuit, bool operands, `TypeMismatch` otherwise. The spellings mix freely in one chain. |
| `a ? b : c` | `if(a, b, c)` | right associative, lowest precedence, depth-counted, short-circuit (section 3). |
| `Math.Abs(x)`, `Math.Round(x, digits)`, `Math.Min(a, b, ...)`, `Math.Max(a, b, ...)` | `abs round min max` | identical argument counts, rules and errors. `Math` is a reserved word; any other member (`Math.Floor`, `Math.PI`) is `UnknownFunction` (reported at the `Math` token, with a suggestion among `Math.Abs Math.Round Math.Min Math.Max`). `Math` alone, or a member without `(`, is `Syntax`. |
| `IF(c, a, b)`, `ROUND`, `ABS`, `MIN`, `MAX`, `SUM` | `if round abs min max sum` | **the Excel set is case-insensitive** (`if`, `If`, `IF`, `iF` all work); every other function name stays case-sensitive (`COUNT(...)` is `UnknownFunction`, suggesting `count`). These six words are reserved in any letter case as names. |
| `SUM(list, "Field")` | `sum(list, "Field")` | **Decision:** `SUM` is exactly `sum`: a list and a text-literal field name. (`SUM(1, 2)` and `SUM(list)` are `WrongArguments`; there is no Excel-style `SUM` over plain numbers.) For a computed value per row use `list.Sum(r => ...)`. |
| `IF` | | **Decision:** `IF` evaluates **only the chosen branch** (exactly like the ternary), requires a bool condition (no truthiness: `IF(1, 2, 3)` is `TypeMismatch`) and takes exactly 3 arguments. Its static type is the common type of the branches when both are known and equal, else `any`. |
| `string.Join(sep, a, b, ...)` | `join(a, b, ...)` with a separator | `string` is a reserved word; only `string.Join` exists (other members are `UnknownFunction`). `sep` is the **first** argument and must be text (`TypeMismatch`); then 1 to 50 values (not lists) rendered as canonical text and joined with `sep` between items. 2 to 51 arguments. `join` stays. Result at most 65,536 characters (`TextTooLong`). |

### 5.2 Methods (method-call syntax on a closed set of names)

A method call is `receiver.Method(args)` where `Method` is **one of** `Sum Count Average Any All ToUpper ToLower Trim ToString` (case-sensitive). There is no dynamic dispatch and no member
lookup: any other name after a `.` is `UnknownMethod` (reported at the method name, before its arguments are read; the suggestion follows section 11 over that list in that order).
A `.Name` that is not followed by `(` is `Syntax` (fields are only readable as `r.Field` inside a lambda, or `list[n].Field`). A method on a receiver of the wrong type is `TypeMismatch`
at run time (the types are not always known before a run). `x.GetType()`, `x.Invoke(...)`, `Type.GetType(...)`, `System.IO.File.ReadAllText(...)`, `Process.Start(...)`, `typeof(x)` and
`new X()` are therefore plain failures: an unknown name, function or method.

| Method | Receiver | Arguments | Result | Rules |
| --- | --- | --- | --- | --- |
| `rows.Sum(r => body)` | list | 1 lambda | number | adds the number the body gives for each row. Empty list: 0. Body not a number: `TypeMismatch`. |
| `rows.Average(r => body)` | list | 1 lambda | number | `sum / count` with the division rule. **Empty list: `EmptyList`** (same as `avg`). |
| `rows.Any(r => body)` | list | 1 lambda | bool | true when the body is true for some row; stops at the first true row. **Empty list: false.** Body not bool: `TypeMismatch`. |
| `rows.All(r => body)` | list | 1 lambda | bool | true when the body is true for every row; stops at the first false row. **Empty list: true.** |
| `rows.Count()` | list | none | number | the number of rows (0 for an empty list). Arguments are `WrongArguments` (a lambda argument is `InvalidLambda`). |
| `x.ToUpper()`, `x.ToLower()` | text | none | text | **ASCII letters only** (a-z / A-Z); every other character is unchanged (so `ß` and `é` do not change). No culture. |
| `x.Trim()` | text | none | text | removes leading and trailing space, tab, CR and LF only (not non-breaking space or other Unicode whitespace). |
| `x.ToString()` | number, text, bool, date | none | text | the canonical text (section 4). |
| `x.ToString("fmt")` | number or date | 1 text **literal** | text | the allow-listed formats below. Text or bool receiver: `TypeMismatch`. A non-literal format is `WrongArguments`; a format not on the list is `InvalidFormat` (at parse time); a number with the date format, or a date with a numeric format, is `InvalidFormat` (at run time). |

The receiver of `Sum Average Any All Count` is any expression that evaluates to a list: in practice a binding (`{{nodes.read_po.output.rows}}.Sum(...)`), since only a binding supplies a list.
Literal calls such as `5.ToString()` do not parse (a number cannot end in `.`); write `(5).ToString()`.

**ToString formats (the whole allow-list; invariant culture; half away from zero; never `-0`).**

- **`yyyy-MM-dd`** (a date only): the UTC date, for example `2026-01-31`.
- **Numeric**: 1 to 32 characters, only `0 # . ,`, at most one `.`. Split at the point. Integer part: its digit characters (commas removed) must read `#...#0...0` (any `#` first, then any `0`);
  a `,` may not be first, last or next to another `,` and turns on **digit grouping in threes with `,`** (the pattern's group sizes are ignored). Fraction part (only when a `.` is
  present, then it is required to be 1 to 10 characters): `0...0#...#` (zeros first), no `,`. At least one digit placeholder overall. Anything else is `InvalidFormat`.
  Meaning: least integer digits = the number of `0` in the integer part; least fraction digits = the number of `0` in the fraction part; most fraction digits = its length.
  Steps: round to the most fraction digits (half away from zero); write the magnitude's canonical text and split at the point; an integer part of `0` is written as nothing, then padded
  on the left with zeros to the least integer digits (so `#.##` of 0 is the empty text and `.00` of 0.5 is `.50`); group in threes when grouped; pad the fraction on the right with zeros
  to the least fraction digits (otherwise it has no trailing zeros); put `-` in front only when the rounded value is below zero. Examples: `0.00`: 1234.5 gives `1234.50`; `#,##0.00`:
  1234567.891 gives `1,234,567.89`; `0`: 2.5 gives `3` and -2.5 gives `-3`; `0.0#`: 1.255 gives `1.26`; `000`: 7 gives `007`; `0.00`: -0.001 gives `0.00`.

### 5.3 Lambdas (row expressions)

A lambda is `p => body` and is **only** accepted as the single argument of `Sum`, `Average`, `Any` and `All`. The rules are enforced by the parser, with reason code `InvalidLambda`
unless stated:

1. The parameter is **one identifier**, not a keyword, function name, `Math`, `string`, or the name of an earlier line (so it can never hide a value). `(r) => ...`, `r, q => ...`,
   `=> ...` and a literal in place of the lambda are refused (`InvalidLambda`, or `WrongArguments` for no argument at all).
2. The body is **one expression** (any precedence, including the ternary and brackets). There are no statements, no assignment (a lone `=` is `InvalidCharacter` as everywhere), and no second lambda.
3. The parameter may be used **only as `p.Field`** with an ASCII field name (the tokenizer already restricts identifiers to ASCII). Bare `p`, `p.a.b`, `p.Field(...)`, `p[0]` and `p.Field[0]` are
   refused. To call a method on a field, wrap it in brackets: `(p.Name).Trim()` (the suggestion says so).
4. **Decision on scope:** inside the body you may also use constants, **earlier-line names** (plain values, so `rows.Any(r => r.Price > limit)` works), **scalar bindings** (`{{tolerance}}`), the
   existing operators, `list[n].Field`, `Count()`, and every pure function and method of this document **except aggregates**. No other row variable exists, and the parameter is not visible after
   the lambda (it is `UnknownName` there).
5. **No aggregate inside a lambda body:** `Sum`, `Average`, `Any`, `All`, `sum` and `avg` (this also forbids nested lambdas) are `InvalidLambda`. (`Count()` and `count(...)` are allowed: they read no rows.)
6. A lambda anywhere else (`abs(r => 1)`, `a = r => 1`, in a ternary) is `InvalidLambda` ("only allowed as the argument of Sum, Average, Any or All"); a `=>` that follows something that is not a
   bare identifier (`1 => 2`, `(r) => 1`) is `Syntax` at the arrow.
7. **Limits:** each row the lambda is run on counts as one row read against the 1,000,000 row-read limit (`TooMuchWork`, shared with `sum`/`avg`); `Any`/`All` count only the rows they reach. The lambda
   body counts one nesting level, plus the levels inside it; the method link and its argument list count too (section 3), so a lambda body has 29 levels of brackets to spare (`TooDeep` at 30).
8. A row that has no value for a field used in the body is `MissingValue` ("a row has no value for field 'F'"); the row-field read is the same as in `sum`.

### 5.4 Reading one row: `list[n].Field`

`list[n].Field` reads one field of the n-th row (0-based). **Decision:** the index is a **constant** whole number written as digits, 0 to 9999 (anything else is `Syntax`: negative, fraction, text,
five or more digits), and it must be followed by `.Field` (a row is never a value on its own: `rows[0]` alone is `Syntax`, with a suggestion). An index past the last row is `IndexOutOfRange`; a row
without the field is `MissingValue`; a receiver that is not a list is `TypeMismatch`; `rows[0].Field(...)` is `Syntax`. The result is whatever the field holds (static type `any`).
Reading a list through an index does not call a lambda, so it is allowed inside a lambda body.

﻿## 6. Evaluation order and errors

1. **Parse everything first.** All lines are parsed (names, functions, methods, lambdas, arguments, formats, limits, tokens) before any line is evaluated. If any line has a parse-time error, the
   failure is the error on the **first such line** and nothing is evaluated. Within one line, tokenizing errors come before parsing errors, and parsing is left to right (the first problem found wins).
2. **Then evaluate in line order.** The failure is the first runtime error by line.
3. Within an expression, operands are evaluated **left to right**, and type checks happen **after** both operands are evaluated (so `"a" + 1/0` is `DivisionByZero`). `and`/`&&` and `or`/`||`
   **short-circuit**: the left operand must be bool (`TypeMismatch` otherwise); `false and x` and `true or x` do not evaluate `x` (so `false and 1/0 > 1` is `false` and a binding in
   the skipped operand is never read). The right operand, when evaluated, must be bool. The ternary and `IF` evaluate the condition (bool), then **only** the chosen branch.
4. A binding is read when evaluated: absent is `MissingValue`; a caller may also give a binding a failed state with a reason code, which is reported as that code.
5. Methods and `string.Join` evaluate the receiver and arguments left to right, then check types. A lambda body runs once per row, in row order, with the row bound to the parameter.

### Reason codes

All failures are Validation failures: never retried, and they follow the step's On error line when it has one.

| Code | Meaning |
| --- | --- |
| `InvalidCharacter` | a character or token the grammar does not allow |
| `Syntax` | not valid by the grammar (no `=`, empty expression, brackets, stray token, bad escape, unterminated text or binding, a bad `[n]`, a field read that is not `r.Field` or `list[n].Field`) |
| `InvalidName` | the name is not allowed |
| `DuplicateName` | a name is defined twice |
| `UnknownName` | uses a name no earlier line defines |
| `UnknownFunction` | calls a function that does not exist (including `Math.X` and `string.X`) |
| `UnknownMethod` | calls a method outside the closed set of methods |
| `InvalidLambda` | a lambda that breaks the rules of 5.3 |
| `InvalidFormat` | a `ToString` format not on the allow-list, or one that does not fit the value (date format for a number, numeric format for a date) |
| `WrongArguments` | wrong argument count, or a non-literal field name or format |
| `NumberOutOfRange` | a number literal or bound number that does not fit exactly |
| `InvalidDate` | not an accepted ISO 8601 date |
| `InvalidArgument` | `round` digits outside 0 to 10 or not whole |
| `MissingValue` | a binding or row field has no value |
| `IndexOutOfRange` | `list[n]` past the last row |
| `TypeMismatch` | operands or receivers of types that cannot be combined |
| `DivisionByZero` | divide by zero |
| `Overflow` | a result that does not fit exactly |
| `EmptyList` | `avg` / `Average` of no rows |
| `ExpressionTooLong` | expression over 2,000 characters |
| `TooManyLines` | more than 50 non-blank lines |
| `TooManyReferences` | (added 2026-11-30, security review N1) more than 64 different `{{references}}` in one step. Message `Line n: this step uses more than 64 different values from the run.` (no suggestion). See the reference limit in section 7 |
| `TooDeep` | nesting over 32 |
| `ListTooLarge` | a list of more than 10,000 rows |
| `TextTooLong` | a text value over 65,536 characters |
| `TooMuchWork` | more than 1,000,000 list rows read by `sum`/`avg` or a lambda method in one evaluation (message `more than 1000000 list rows would be read`), or more than 5,000,000 work units in one evaluation (message `the calculation would do more than 5000000 units of work`); see "Work budget" in section 7 |
| `InvalidText` | (added 2026-11-30) a bound JSON string or property name holds a lone UTF-16 surrogate (JSON allows the `\ud800` escape, text cannot hold it). Raised only by the JSON-to-value bridge, so it reaches the line that uses the binding as a failed binding: message `Line n: the text is not valid Unicode (it holds a lone surrogate) (in '{{ref}}').` |
| `TimedOut` | (added 2026-11-30) the host's wall-clock deadline fired during evaluation. Only a host passes a token, so no vector uses it. Message `Line n: the calculation took too long and was stopped.` |
| `InternalError` | (added 2026-11-30) an unexpected exception was caught by the host calculator. Line 0, message `The calculation failed unexpectedly (an internal error); no value is shown.` with no exception text. No vector uses it. |

The message and structured error are specified in sections 10 to 12.

## 7. Limits

| Limit | Value | Code |
| --- | --- | --- |
| Expression length (text after `=`, trimmed) | 2,000 characters | `ExpressionTooLong` |
| Non-blank lines per step | 50 | `TooManyLines` |
| Different `{{references}}` per step (added 2026-11-30, N1) | 64 | `TooManyReferences` |
| Nesting depth | 32 | `TooDeep` |
| Rows in a list | 10,000 | `ListTooLarge` |
| Name length | 64 | `InvalidName` |
| Binding reference length | 500 | `Syntax` |
| Text value length | 65,536 | `TextTooLong` |
| List rows read by `sum`/`avg`/lambda methods per evaluation | 1,000,000 | `TooMuchWork` |
| Row index in `list[n]` | 0 to 9,999 | `Syntax` / `IndexOutOfRange` |
| ToString format length | 32 characters (fraction part 10) | `InvalidFormat` |
| Suggestion work | at most 100 candidates, words up to 64 characters | (no suggestion) |
| Number | 28 significant digits, 28 decimals, 400 characters of text | `NumberOutOfRange` / `Overflow` |
| Work units per evaluation | 5,000,000 | `TooMuchWork` |
| Result object | the step output cap (applied by the Runner, not the engine) | |

### Reference limit (security review N1)

A step may use at most **64 different** `{{references}}`. Each reference costs the host a pass over a node output (up to 256 KB) inside the orchestration, so the count is bounded like every other binding path.
The exact rule, which a port must reproduce:

- A reference is counted by its trimmed text between the braces, **case-sensitive, exactly as written**: `{{a}}` and `{{A}}` are two references; the same text used twice, on one line or many, is one. Text literals never hold references.
- `Parse` counts while it walks the lines (so only the first 50 non-blank lines count, and a line that fails earlier than the tokenizer counts nothing): for each line that reaches the tokenizer, after the expression tokenizes and **before** it is parsed, go through its binding tokens in text order. A reference already counted is skipped. A new one when 64 are already counted fails the line with `TooManyReferences`, at **that line and the column of that reference's opening `{{`** (the first reference over the limit in text order). A reference over the limit is not counted, so every later line with a new reference fails the same way; a line that fails with `TooManyReferences` still keeps its name defined (type `any`) like any other line error.
- The host's resolver (`FindBindings` over all lines) fails closed on the same limit: with more than 64 different references it resolves nothing, and the step then fails with the `Parse` error above.
- Message: `Line n: this step uses more than 64 different values from the run.` (`n` and the column as above; `suggestion` null). Vectors: "references:" in the vector file (64 pass, 65 fail, repeats free, case variants distinct, the mid-line case).

### Work budget (security review S1)

One evaluation (all lines of a step together) is charged work units, and fails with `TooMuchWork` the moment the running total **exceeds 5,000,000** (a total of exactly 5,000,000 passes). The units, which a port must reproduce exactly:

| What | Units |
| --- | --- |
| each expression node evaluated (every literal, name, binding, field read, operator node, call, method and lambda body, **every time it is evaluated**, so a lambda body node costs once per row) | 1 |
| each list row read by `sum`/`avg` or by a lambda method (`Sum`, `Average`, `Any`, `All`), in addition to the body's nodes | 1 |
| each `+`, `-` or `*` step of an arithmetic chain (an operand node costs its own unit; the chain node costs one; a chain of n operators is n steps) | 1 |
| each `/` step | 8 |
| text operations, ceil(characters / 64) where characters is: the receiver length for `ToUpper`, `ToLower`, `Trim`; the result length for `ToString()`, `join` and `string.Join`; (left length + right length) for `==`, `!=`, `<`, `<=`, `>`, `>=` when **both** sides are text; the text length of each argument that is text (not already a date) for `days` and `date` | ceil(n / 64) (0 for empty) |
| `ToString(format)` | 1 (after the node) |
| `count`, `Count`, `list[n].Field`, `abs`, `round`, `min`, `max`, `and`, `or`, `not`, ternary | their node units only |

The charge is made **before** the work is done, and the failure points at the node being evaluated (so for a node charge, the column of that node; for an arithmetic step, the operator; for a row read or text operation, the node of the call or method). The row-read limit (1,000,000, message `more than 1000000 list rows would be read`) is checked first and separately, so 1,000,000 row reads pass and the 1,000,001st fails whatever the units are. Trivial row reads cost 1 unit (`sum`) or 2 to 3 (a lambda), so one million of them stay well inside 5,000,000 units.
With the Runner's host deadline (a linked token checked every 1,024 units, 5 seconds by default) as a backstop; the pure engine has no clock. Measured on the build machine (Release): the worst shapes (10,000 rows, 50 lines of 490 products or 400 divisions) stop at the budget in about 0.2 to 0.4 seconds.

The engine's arithmetic uses 128-bit integers for the common small cases (exact, same results as the big-number path) and falls back to big integers otherwise; a port may use any exact method.

## 8. Static check (live check, promotion)

`Validate`/`Parse` reports one entry per non-blank line: `line`, `name` (null when the name part is unreadable), `type` and `error`. It is the parse-time part of section 6 only:
no value is computed, so `1 / 0`, `"a" + 1`, `round(1, 99)` and a method on a wrong-typed receiver are **not** static errors.

- A line with an error keeps its name defined (type `any`) so later lines do not report a cascading `UnknownName`; the entry has `type` null.
- Inferred `type`: number literal, `+ - * /`, prefix `-`, `abs round min max sum count avg days`, `Math.X`, `Sum Count Average` give `number`; text literal, `join`, `string.Join`, `ToUpper ToLower Trim ToString` give `text`;
  `true`/`false`, comparisons, `and or not && || !`, `Any All` give `bool`; `date` gives `date`; a ternary or `IF` gives the common type of its two branches when both are known and equal, otherwise `any`;
  a lone binding (or a name or brackets around one), `list[n].Field` and `r.Field` give `any`; a name gives its line's type.
- Names are reported when the name part is a valid name, even if the line has another error; `InvalidName`, a missing `=` and `TooManyLines` have a null name.
- An entry with an error also carries the error's `column`, `message` and `suggestion` (section 9).

## 9. Test vector file

`src/Expressions/test-vectors/expression-vectors.json` is an array of vectors, one per line. Both languages load it; decimals and dates are strings so they agree exactly.
`src/Expressions/test-vectors/expression-vectors.meta.json` (added 2026-11-30) is a sibling `{"vectorCount": N, "evaluateCount": E, "validateCount": V}`; each language's test asserts the **exact** counts of the array (a validate vector has `"kind":"validate"`, every other vector is an evaluate vector), so a vector cannot be dropped silently. Change the numbers in the same commit as any added or removed vector.

```jsonc
{ "name": "...", "lines": [ ... ], "bindings": { ... }, "expected": { ... } }                  // evaluate (default)
{ "name": "...", "kind": "validate", "lines": [ ... ], "expected": { "lines": [ ... ] } }      // static check
```

- **lines**: physical lines (the text is the lines joined with `\n`; line number = index + 1). An item is a string, or a **generator**:
  - `{"concat": [part, ...]}`: one line made by concatenating parts; a part is a string or `{"repeat": "<unit>", "count": N}` (the unit repeated N times);
  - `{"lines": {"count": N, "template": "v{i} = {i}"}}`: N lines, with `{i}` replaced by 1..N;
  - `{"lines": {"count": N, "templateConcat": [part, ...]}}` (added 2026-11-30): the same, but the template is built like a `concat` (strings and `{"repeat","count"}` parts, for the repeated-multiplication and repeated-sum lines of the work-budget vectors); `{i}` is replaced in the built text.
  A `concat` part may also be `{"codeUnit": 55296}` (added 2026-11-30): one UTF-16 code unit with that number, to build a lone surrogate (a JSON file cannot carry one as text).
  The reference-limit vectors reuse the plain `{"lines": {"count": N, "template": "v{i} = {{a{i}}} + {{b{i}}}"}}` form (two distinct references per line) followed by one literal line; no new generator was needed.
  Generators are used for the limit vectors (2,000-character expressions, 50/51 lines, depth, text and list sizes, thousands-deep ternary and `!` chains, row-read limits) to keep the file small.
  A line item may be any JSON string, so control characters appear as `\u0001`-style escapes and non-ASCII characters appear as themselves.
- **bindings**: reference text (trimmed, as between the braces) to a typed value. A reference that is absent is a missing value. A typed value is one of:
  - `{"type":"number","value":"12.50"}`; `{"type":"text","value":"..."}`; `{"type":"bool","value":true}`;
  - `{"type":"text","repeat":N,"unit":"a"}`: text made of the unit repeated N times;
  - `{"type":"list","value":[ {"Field": <typed scalar>, ...}, ... ]}`, or `{"type":"list","repeat":N,"row":{...}}`: N identical rows;
  - `{"error":"<ReasonCode>"}`: a binding that failed with that code (used where the caller could not turn the value into one);
  - `{"json":"<raw JSON text>"}` or `{"jsonConcat":[part, ...]}` (added 2026-11-30): the binding is whatever the engine's JSON bridge makes of that raw JSON text (C# `JsonValues.FromJson`): a value, or a failed binding with `NumberOutOfRange`, `InvalidText`, `TypeMismatch` (not valid JSON, for example leading zeros) and so on. Used for the number-text limits and lone surrogates in bound JSON; a port's bridge must give the same code or value.
  Bound values are never dates (a date binding is JSON text; use `date()`).
- **expected** (evaluate): either
  - `{"values": {"name": {"type":"number|text|bool|date","value":"..."}, ...}}`: every value, **in line order** (bool `value` is a JSON boolean; all others strings, canonical text); or
  - `{"error": {"line": n, "code": "Code", "column": c, "message": "...", "suggestion": "..."|null}}`: the failure (first error, by the rules in section 6). **All five fields are always present** (changed
    2026-11-29; before that only `line` and `code`). `column` is the 1-based column (section 12), `message` is the exact message (section 10, a TypeScript port must match it character for character),
    `suggestion` is the exact suggestion sentence or `null`; when it is not null it is also the last sentence of `message`; or
  - for generated input, `{"count": N, "samples": {"name": {typed value}}, "lengths": {"name": textLength}}`: the number of values and spot checks.
- **expected** (validate): `{"lines": [ {"line": n, "name": "x"|null, "type": "number|text|bool|date|any"|null, "error": "Code"|null}, ... ]}`, one entry per non-blank line in order. **An entry whose `error` is not
  null also has `"column": c, "message": "...", "suggestion": "..."|null`** (the same meanings as above); an entry whose `error` is null has none of the three.
- Every error vector is also checked for the message rules: it starts with `Line <line>: `, is one line, and contains no text value taken from a binding.

## 10. Failure shape and messages

A failure is `{ line, name, code, message, column, suggestion }`: `line` and `column` are 1-based, `name` is the line's name when it can be read, `code` is a reason code (section 6), `suggestion` is a
sentence or null. The **message** is

```
"Line " + line + ": " + body + "." + ( suggestion == null ? "" : " " + suggestion )
```

`body` is plain wording that never contains a bound value; it may quote only **authored text**: a name, function, method or binding reference written in the expression, a field name written in the
expression, a row index written in the expression, the type words below, or fixed text. (The step's own On-error handling and logs carry only the line number and the code.) `<c>` in a body is a character
shown as itself when it is U+0020..U+007E and otherwise as `U+` plus the UTF-16 unit in at least four upper-case hex digits (so a message never holds a control or exotic character). Type words are
`number text bool date list`. `{{ref}}` stands for the reference written with its braces.

Bodies (the **exact** text a port must produce). `<...>` is filled in; everything else is literal.

| Code | Body | Where |
| --- | --- | --- |
| `Syntax` | `this line has no '='; write each line as name = expression` | line |
| `InvalidName` | `'<name>' is a keyword or function name and cannot be used as a name` (when the name has the right shape) or `the name before '=' is not valid; use 1 to 64 letters, digits or underscores, not starting with a digit` | line |
| `DuplicateName` | `'<name>' is already defined on an earlier line` | line |
| `Syntax` | `there is nothing after '='; write the expression to calculate` | line |
| `ExpressionTooLong` | `the expression is longer than 2000 characters` | line |
| `TooManyLines` | `there are more than 50 lines; at most 50 are allowed` | line |
| `InvalidCharacter` | `character '<c>' is not allowed here`; inside text: `character '<c>' is not allowed inside text` | token |
| `Syntax` (tokens) | `a number cannot end with '.'; write digits after the point` / `a number cannot be followed by letters or '_'; put an operator between them` / `text is missing its closing quote` / `text can only escape a quote (\") or a backslash (\\)` / `'{{' is missing its closing '}}'` / `a value from a step must end with '}}', not a single '}'` / `a {{...}} reference cannot contain '{' or control characters` / `a {{...}} reference must be 1 to 500 characters` | token |
| `Syntax` (parser) | `expected <E> but found <F>`. `<F>` is `the end of the expression`, `the number '<digits>'`, `a text value`, `a {{...}} value`, or `'<symbol or identifier>'`. `<E>` is one of `a value`, `the end of the expression`, `')'`, `']'`, `',' or ')'`, `':' to finish 'condition ? a : b'`, `a whole row number such as [0]`, `a method name after '.'`, `a field name after '.'`, `a Math member such as Abs`, `Join after 'string.'`, `'(' after Math.<Member>`, `'(' after string.Join` | token found |
| `Syntax` (other) | `a row number can be at most 9999` / `a row of a list cannot be used on its own` / `'<field>' is a field, not a method` / `'.<name>' is not a method call; fields can only be read as r.Field inside a lambda or as list[0].Field` / `'Math' must be followed by a member, for example Math.Abs(x)` / `'string' must be followed by .Join(separator, a, b, ...)` | see 12 |
| `TooDeep` | `the expression is nested more than 32 levels deep` | token being read |
| `NumberOutOfRange` | `the number is too large or too precise to hold exactly` | the number |
| `UnknownName` | `unknown name '<name>'` | the name |
| `UnknownFunction` | `unknown function '<name>'`, `unknown function 'Math.<member>'`, `unknown function 'string.<member>'` | the name (the `Math` / `string` token for members) |
| `UnknownMethod` | `unknown method '<name>'` | the method name |
| `WrongArguments` | `'<written>' expects <N> but got <n>` (`<N>`: `1 argument`, `2 arguments`, `3 arguments`, `2 to 50 arguments`, `1 to 50 arguments`, `2 to 51 arguments`; `<written>` is the name as written, `Math.Abs` for members); `'<written>' needs a text literal such as "Field" as its second argument`; `'<Method>' expects no arguments but got <n>`; `'ToString' expects no argument or 1 argument but got <n>`; `'ToString' needs a text literal format such as "0.00"`; `'<Method>' expects 1 argument (a lambda such as r => r.Field) but got 0` | the function / method name |
| `InvalidLambda` | `a lambda (=>) is only allowed as the argument of Sum, Average, Any or All` / `'<M>' needs a lambda such as r => r.Field as its argument` / `the lambda parameter '<p>' is a keyword, a function name or the name of an earlier line` / `a lambda body cannot contain Sum, Average, Any, All, sum or avg` / `'<p>' is a row and cannot be used on its own; read a field as <p>.Field` / `'<p>.<Field>' must be used as a plain field; nothing may follow it directly` | see 12 |
| `InvalidFormat` | `that ToString format is not allowed` (parse time); `the format yyyy-MM-dd is for dates but the value is a number` / `a numeric format needs a number but the value is a date` (run time) | the format literal |
| `MissingValue` | `'{{ref}}' has no value` / `a row has no value for field '<Field>'` / `row <n> has no value for field '<Field>'` | the binding / row read |
| `IndexOutOfRange` | `the list has no row at index <n>` | the `[` |
| `TypeMismatch` | `expected a number but found <T>` / `expected text but found <T>` / `expected true or false but found <T>` / `expected a list but found <T>` / `expected a date or ISO date text but found <T>` / `cannot compare <T1> with <T2>` / `ToString with a format needs a number or a date but found <T>` / `'{{ref}}' is a list, not a single value` / `a list cannot be used as a single value` / `a line's result cannot be a list` | the operand (the comparison operator for `cannot compare`) |
| `InvalidDate` | `the text is not a valid ISO 8601 date; use yyyy-MM-dd or yyyy-MM-ddTHH:mm:ssZ` | the argument |
| `InvalidArgument` | `the digits of round must be a whole number from 0 to 10` | the digits argument |
| `DivisionByZero` | `cannot divide by zero` | the `/` |
| `Overflow` | `the result is too large or too precise to hold exactly` | the operator, else the call |
| `EmptyList` | `cannot average a list with no rows` | the call / method |
| `ListTooLarge` | `the list has more than 10000 rows` | the binding |
| `TextTooLong` | `the text is longer than 65536 characters` | the call (the expression start for a line result) |
| `TooMuchWork` | `more than 1000000 list rows would be read` | the call / method |
| any code, from a failed binding | `<fallback wording of the code> (in '{{ref}}')` using the fallback table below | the binding |

Fallback wordings (used only for a binding that arrives with a failure code, and as the body of any code that has no specific wording): `InvalidCharacter` a character that is not allowed here was found; `Syntax` the expression is not written correctly;
`InvalidName` the name before '=' is not allowed; `DuplicateName` the name is already defined on an earlier line; `UnknownName` the name is not defined on an earlier line; `UnknownFunction` the function does not exist;
`UnknownMethod` the method does not exist; `InvalidLambda` the lambda is not allowed here; `InvalidFormat` the format is not allowed; `IndexOutOfRange` the list has no row at that index;
`WrongArguments` a function was given the wrong arguments; `NumberOutOfRange` the number is too large or too precise to hold exactly; `InvalidDate` the value is not a valid ISO 8601 date;
`InvalidArgument` an argument is outside its allowed range; `MissingValue` a value is missing; `TypeMismatch` values of types that cannot be combined were used together; `DivisionByZero` cannot divide by zero;
`Overflow` the result is too large or too precise to hold exactly; `EmptyList` cannot average a list with no rows; `ExpressionTooLong` the expression is longer than the expression limit;
`TooManyLines` there are more lines than the limit allows; `TooDeep` the expression is nested too deeply; `ListTooLarge` the list has more rows than the limit allows;
`TextTooLong` the text is longer than the limit allows; `TooMuchWork` more list rows would be read than the limit allows; any other code: the calculation failed.

**Suggestions that are not "Did you mean".** `InvalidCharacter`: `=` gives `Use '==' to compare two values; a single '=' only separates a name from its expression.`; `&` gives `Use '&&' or 'and' to combine conditions.`;
`|` gives `Use '||' or 'or' to combine conditions.`; `'` gives `Use double quotes for text, for example "abc".`; `{` gives `A value from a step is written {{nodes.step.output.field}}.`. A function written
as a name (`a = round + 1`): `'<word>' is a function; call it like <word>(...).`. A `=>` found by the parser as a stray token: `Use => only inside Sum, Average, Any or All, for example rows.Sum(r => r.Price).`; a lambda in the wrong place:
`For example rows.Sum(r => r.Price).`. A list from a binding used as a single value: `Use {{ref}}.Sum(r => r.Field) to add a field, {{ref}}.Count() to count rows, or {{ref}}[0].Field to read one row.`.
`list[n]` on its own: `Read one field of the row, for example list[<n>].Field.`. The lambda text variants: `Write the row name, then =>, then one expression, for example r => r.Price * r.Quantity.`;
`Use a short new name such as r.`; `Calculate the inner value on an earlier line and use its name here.`; `To call a method on a field, wrap it in brackets, for example (<p>.<Field>).Trim().` (only when the field is followed by `.`).
`sum`/`avg` with a non-literal field: `To add a computed value per row use list.Sum(r => r.Field * 2).`. A bad format: `Use only the characters 0 # . and , (for example "0.00" or "#,##0.00"), or "yyyy-MM-dd" for a date.`.

## 11. How "Did you mean" suggestions are computed (so a port reproduces them exactly)

Used for `UnknownName`, `UnknownFunction` (plain, `Math.X`, `string.X`) and `UnknownMethod` only, and only when the word is not one of the special cases above (a function written as a name).

1. The **unknown word** is the identifier as written (for `Math.Rund` the member `Rund`; for `string.X` the member). A word longer than 64 characters gets no suggestion.
2. **Candidates**, in this fixed order, at most the first **100** are considered (each has a *match text* and a *display text*):
   - `UnknownName`: (a) the names defined by **earlier lines of the step, in definition order** (a line with an error still defines its name; match = display = the name); then (b) the function catalog in this order
     `abs round min max sum count avg join days date if` (match = the word, display = the word plus `(...)`, for example `sum(...)`); then (c) the **distinct binding references used anywhere in the first 50 non-blank lines
     of the step**, in order of first appearance (match = the text after the last `.` of the reference, or the whole reference; display = the reference in `{{` `}}`).
   - `UnknownFunction` (plain): the function catalog above (match = display = the word).
   - `UnknownFunction` (`Math.<member>`): `Abs Round Min Max` with display `Math.Abs` etc.; (`string.<member>`): `Join` with display `string.Join`.
   - `UnknownMethod`: `Sum Count Average Any All ToUpper ToLower Trim ToString` (match = display).
3. **Distance**: Levenshtein (insert, delete, substitute each cost 1; no transposition) between the ASCII-lower-cased unknown word and the ASCII-lower-cased match text (only `A-Z` are folded). So a case-only
   difference has distance 0.
4. **Accept** a candidate when its distance is **at most** 1 (unknown word of 1 to 4 characters), 2 (5 to 8 characters) or 3 (9 or more) **and** strictly less than the length of the unknown word
   (so a one-character word is only matched case-insensitively).
5. **Pick** the accepted candidate with the **smallest distance**; on a tie the **earliest** candidate in the order of step 2. No accepted candidate means no suggestion.
6. The suggestion is `Did you mean '<display>'?`.

## 12. Columns

`column` is **1-based, counted in UTF-16 units from the start of the physical line** (spaces and tabs before the expression count). For a failure inside an expression it is
`(index of the expression's first character in the line) + (the failure's position in the expression) + 1`, where the expression is the text after the first `=` with leading and trailing spaces and tabs removed
and the position is 0-based. Line-level failures use fixed columns: no `=`, `InvalidName`, `DuplicateName` and `TooManyLines` point at the **first character that is not a space or tab**; an empty expression points at the
`=`; `ExpressionTooLong` at the expression's first character.

The **position** of each failure inside the expression:

- Tokenizer: the offending character; a number problem the number's first digit; an unterminated text its opening quote; a bad escape its backslash; a control character inside text that character; a binding problem its `{{`.
- Parser: the token found (the end of the expression is one past the last character). `TooDeep`: the token being read when the 33rd level was entered. `UnknownName`: the name; `UnknownFunction`,
  `WrongArguments` for functions and `Math.X` / `string.Join`: the function name token (the `Math` / `string` token for members); `UnknownMethod` and method argument problems: the method name; `InvalidFormat`: the
  format literal; a lambda in the wrong place: the identifier (or the parameter); a lambda that is not a lambda: the offending token; an aggregate inside a lambda: the aggregate's method or function name; the row variable
  misused: the start of `r`; a bad `[n]`: the token found, or for "a row of a list cannot be used on its own" the token after the `]`; `NumberOutOfRange`: the number.
- Runtime: the **node** that failed, as follows. A number, text, binding or name: its first character. A binary arithmetic step: a type mismatch points at the operand, `DivisionByZero` and `Overflow` at the
  operator. A comparison: the operator. `-`, `not` and `!`: the operator. A logic chain operand that is not bool: that operand. A ternary or `IF`: a non-bool condition points at the condition; a failure in a branch
  points inside the branch. A function call: the function name (the `Math` token for `Math.X`; `round` digits: the digits argument; a date argument: that argument). A method call: the method name (a receiver of the wrong type:
  the receiver expression). A lambda body failure: inside the body, where the node is. `list[n].Field`: the `[` (a receiver that is not a list: the receiver). A line result that is a list or too long: the start of the expression
  (or the binding for a bare list).
  If a runtime failure has no more specific position it takes the position of the innermost node being evaluated, as described.
