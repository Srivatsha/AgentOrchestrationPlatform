// File: tailwind.config.js
// Maps Tailwind's theme keys onto the shared design-token custom properties defined in
// frontend/design-tokens/tokens.css, exactly as that file's own README prescribes. This file
// does not define a single literal color/size value itself -- every value here is a `var(...)`
// reference into the one token source Console and Studio both read, so a theme change (light/
// dark, or a future rebrand) happens by editing tokens.css once, never by editing this file or
// any component.

/** @type {import('tailwindcss').Config} */
export default {
  content: ['./index.html', './src/**/*.{ts,tsx}'],
  theme: {
    extend: {
      colors: {
        bg: 'var(--color-bg)',
        surface: 'var(--color-surface)',
        'surface-2': 'var(--color-surface-2)',
        'table-head': 'var(--color-table-head)',
        'table-head-ink': 'var(--color-table-head-ink)',
        'surface-raised': 'var(--color-surface-raised)',
        ink: 'var(--color-ink)',
        'ink-soft': 'var(--color-ink-soft)',
        'ink-muted': 'var(--color-ink-muted)',
        line: 'var(--color-line)',
        border: 'var(--color-border)',
        accent: 'var(--color-accent)',
        'accent-hover': 'var(--color-accent-hover)',
        focus: 'var(--color-focus-ring)',
        'accent-ink': 'var(--color-accent-ink)',
        'accent-tint': 'var(--color-accent-tint)',
        'accent-text': 'var(--color-accent-text)',
        'accent-wash': 'var(--color-accent-wash)',
        'code-bg': 'var(--color-code-bg)',
        'header-bg': 'var(--color-header-bg)',
        'header-ink': 'var(--color-header-ink)',
        'header-rule': 'var(--color-header-rule)',
        'header-hover': 'var(--color-header-hover)',
        'header-active': 'var(--color-header-active)',
        'header-divider': 'var(--color-header-divider)',
        'header-mark': 'var(--color-header-mark)',
        'header-badge-bg': 'var(--color-header-badge-bg)',
        'header-badge-ink': 'var(--color-header-badge-ink)',
        'header-badge-prod-bg': 'var(--color-header-badge-prod-bg)',
        'header-badge-prod-ink': 'var(--color-header-badge-prod-ink)',
        'header-focus': 'var(--color-header-focus)',
        success: 'var(--color-success)',
        'success-tint': 'var(--color-success-tint)',
        danger: 'var(--color-danger)',
        'danger-tint': 'var(--color-danger-tint)',
        'danger-ink': 'var(--color-danger-ink)',
        'danger-hover': 'var(--color-danger-hover)',
        warning: 'var(--color-warning)',
        'warning-tint': 'var(--color-warning-tint)',
        info: 'var(--color-info)',
        'info-tint': 'var(--color-info-tint)',
        human: 'var(--color-human)',
        'human-tint': 'var(--color-human-tint)',
        'syn-key': 'var(--color-syn-key)',
        'syn-string': 'var(--color-syn-string)',
        'syn-number': 'var(--color-syn-number)',
        'syn-boolean': 'var(--color-syn-boolean)',
        'syn-null': 'var(--color-syn-null)',
        'syn-punct': 'var(--color-syn-punct)',
        'syn-keyword': 'var(--color-syn-keyword)',
        'syn-comment': 'var(--color-syn-comment)',
      },
      fontFamily: {
        sans: ['var(--font-body)'],
        display: ['var(--font-display)'],
        mono: ['var(--font-mono)'],
      },
      fontSize: {
        xs: 'var(--text-xs)',
        sm: 'var(--text-sm)',
        base: 'var(--text-base)',
        lg: 'var(--text-lg)',
        xl: 'var(--text-xl)',
        '2xl': 'var(--text-2xl)',
        brand: 'var(--text-brand)',
      },
      borderRadius: {
        sm: 'var(--radius-sm)',
        md: 'var(--radius-md)',
        lg: 'var(--radius-lg)',
        full: 'var(--radius-full)',
      },
      boxShadow: {
        sm: 'var(--shadow-sm)',
        md: 'var(--shadow-md)',
        lg: 'var(--shadow-lg)',
      },
      height: {
        header: 'var(--header-height)',
        footer: 'var(--footer-height)',
      },
      minHeight: {
        header: 'var(--header-height)',
        footer: 'var(--footer-height)',
      },
    },
  },
  plugins: [],
};
