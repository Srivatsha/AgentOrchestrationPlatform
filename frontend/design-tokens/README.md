# Shared design tokens — Console & Studio

`tokens.css` is the one fixed source both `build-console-ui` and `build-agent-studio-ui` extend their Tailwind theme from. Neither app defines its own color/type-scale values.

**How to consume it (both apps, identically):**

```js
// tailwind.config.js
module.exports = {
  theme: {
    extend: {
      colors: {
        bg: 'var(--color-bg)',
        surface: 'var(--color-surface)',
        'surface-2': 'var(--color-surface-2)',
        ink: 'var(--color-ink)',
        'ink-soft': 'var(--color-ink-soft)',
        'ink-muted': 'var(--color-ink-muted)',
        line: 'var(--color-line)',
        border: 'var(--color-border)',
        accent: 'var(--color-accent)',
        'accent-ink': 'var(--color-accent-ink)',
        'accent-tint': 'var(--color-accent-tint)',
        success: 'var(--color-success)',
        'success-tint': 'var(--color-success-tint)',
        danger: 'var(--color-danger)',
        'danger-tint': 'var(--color-danger-tint)',
        warning: 'var(--color-warning)',
        'warning-tint': 'var(--color-warning-tint)',
      },
      fontFamily: {
        sans: ['var(--font-body)'],
        display: ['var(--font-display)'],
        mono: ['var(--font-mono)'],
      },
    },
  },
};
```

Import `tokens.css` once at the app's entry point, before any component styles.

**If a token you need doesn't exist yet:** add it to `tokens.css` first (both light and dark blocks), commit that change, then use it — don't hardcode a value in a component and don't invent a parallel token file. If both Console and Studio are being built at the same time and you're not sure whether the other has already added something, re-read this file fresh before adding — the same concurrent-write discipline as the backend's shared ledger files applies here too.

**Semantic status colors are not the brand accent.** `success`/`danger`/`warning` map onto run and approval state (see `tokens.css`'s own comment for the exact mapping to `ref.RunStatusCodes`/`ref.ApprovalStatusCodes`) and must never be reused for decoration; `accent` is the only brand color and must never be reused to mean a status.

## Tokens added by `build-console-design-system`

Every token below exists in the light block and both dark blocks of `tokens.css` (the `prefers-color-scheme` block and `[data-theme="dark"]`), and is mapped in `frontend/console/tailwind.config.js`. Change a value here once and every button, tab, header and footer follows.

| Token | Tailwind name | Purpose |
|---|---|---|
| `--color-accent-hover` | `bg-accent-hover` | Hover fill of `btn-primary`. |
| `--color-danger-ink` | `text-danger-ink` | Text on a solid danger fill (`btn-danger`). White on the light red, near-black on the lighter dark-theme red, so both pass AA. |
| `--color-danger-hover` | `bg-danger-hover` | Hover fill of `btn-danger`. |
| `--color-focus-ring` | `ring-focus` | The keyboard focus ring on every focusable element. Defaults to the accent; override alone to diverge. |
| `--shadow-sm` / `--shadow-md` / `--shadow-lg` | `shadow-sm` / `shadow-md` / `shadow-lg` | Elevation scale: cards, menus and popovers, dialogs. Heavier in dark theme. |
| `--header-height` | `h-header`, `min-h-header` | Application header height. |
| `--footer-height` | `h-footer`, `min-h-footer` | Application footer height. |
| `--radius-full` | `rounded-full` | Pills, avatars, badges. |

Surface levels already existed and are the scale to use: `bg` (page), `surface` (cards, header, footer), `surface-2` (hover and secondary fills), `surface-raised` (menus, dialogs).

`--color-ink-muted` was darkened in both themes so small muted text meets 4.5:1 against the page background. Use `ink-soft` or stronger for text that matters; `ink-muted` is for hints and placeholders.

### Proving a one-file change

Open the style guide (`/dev/ui`, dev server only) and edit `--color-accent` in `tokens.css`: the primary button, active tab, header mark, nav highlight and focus ring all change with no other edit.

## Tokens added by `build-code-viewer`

Syntax colours for `CodeBlock` and `JsonView` (and the Live config Structure view). Defined in the light block and both dark blocks, mapped in `tailwind.config.js` as `text-syn-*`. Every one is at least 4.5:1 (AA) on `bg`, `surface` and `surface-2` in its theme; run `node frontend/console/scripts/syntax-contrast.mjs` after changing any of them (it reads `tokens.css` and exits non-zero on a failure).

| Token | Tailwind name | Paints |
|---|---|---|
| `--color-syn-key` | `text-syn-key` | JSON object keys, field names, links |
| `--color-syn-string` | `text-syn-string` | String literals |
| `--color-syn-number` | `text-syn-number` | Numbers |
| `--color-syn-boolean` | `text-syn-boolean` | `true` and `false` |
| `--color-syn-null` | `text-syn-null` | `null` |
| `--color-syn-punct` | `text-syn-punct` | Braces, brackets, commas, colons, operators |
| `--color-syn-keyword` | `text-syn-keyword` | Language keywords and `{{ binding }}` expressions |
| `--color-syn-comment` | `text-syn-comment` | Comments |

Not for status or decoration: status keeps `success`, `danger` and `warning`.

