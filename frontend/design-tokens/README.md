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
