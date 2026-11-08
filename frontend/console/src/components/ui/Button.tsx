/**
 * File: Button.tsx
 * The one button component. It only picks a class from the shared set in `index.css`
 * (`btn-primary`, `btn-secondary`, `btn-ghost`, `btn-danger`, `btn-danger-text`, plus the
 * `btn-sm` and `btn-icon` modifiers), so a look change is an `index.css` / `tokens.css` edit and
 * never a component edit. Pages may also put those classes directly on an `<a>` or `<Link>` when
 * it must navigate; use this component for real buttons.
 *
 * Updated 2026-11-08 (build-console-design-system): the button forwards its ref so a menu can anchor to it.
 */
import { forwardRef, type ButtonHTMLAttributes } from 'react';

/** The visual variants, one per shared button class. */
export type ButtonVariant = 'primary' | 'secondary' | 'ghost' | 'danger' | 'danger-text';

/** The sizes: `md` is the default, `sm` is compact, `icon` and `icon-sm` are square icon-only controls. */
export type ButtonSize = 'md' | 'sm' | 'icon' | 'icon-sm';

/** Props of {@link Button}: every native button attribute, plus `variant` and `size`. */
export interface ButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  /** Visual variant; defaults to `secondary`. Use `danger` only for the confirm of a destructive action. */
  variant?: ButtonVariant;
  /** Size; defaults to `md`. An icon-size button has no text, so it must carry an `aria-label`. */
  size?: ButtonSize;
}

/**
 * Builds the class string for a variant and size, so links can reuse exactly what buttons use.
 * @param variant The visual variant.
 * @param size The size.
 * @returns The space-separated shared class names.
 * @remarks
 * Steps:
 * 1. Start with the variant's `btn-*` class.
 * 2. Add `btn-sm` for the compact sizes and `btn-icon` for the icon sizes.
 */
export function buttonClass(variant: ButtonVariant = 'secondary', size: ButtonSize = 'md'): string {
  const parts = [`btn-${variant}`];
  if (size === 'sm' || size === 'icon-sm') parts.push('btn-sm');
  if (size === 'icon' || size === 'icon-sm') parts.push('btn-icon');
  return parts.join(' ');
}

/**
 * A button using the shared look. Forwards its ref (e.g. so a menu can anchor to it).
 * @param props See {@link ButtonProps}. `type` defaults to `button` so it never submits a form by accident.
 */
export const Button = forwardRef<HTMLButtonElement, ButtonProps>(function Button(
  { variant = 'secondary', size = 'md', type = 'button', className, ...rest },
  ref,
) {
  const classes = className ? `${buttonClass(variant, size)} ${className}` : buttonClass(variant, size);
  return <button ref={ref} type={type} className={classes} {...rest} />;
});
