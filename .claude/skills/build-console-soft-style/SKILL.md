---
name: build-console-soft-style
description: Tier 9 (staged, owner go-ahead needed) — a per-user UI style choice, Enterprise (default) or Soft, built on new shape and depth tokens, with accessibility guardrails.
---

# Build: Console UI Style, Enterprise and Soft

## Status: STAGED
The owner approved the design on 2026-11-11 and said to **stage it for later**. Do not schedule or dispatch this chunk until the owner says go.

## Tier & dependencies
- Tier: 9
- Depends on: `build-console-brand` (merged `ec86101`, follow-ups `56b047b`), `build-console-design-system`, `build-tenant-switcher` (user menu with the Theme choice)

## Source of truth: owner decisions, 2026-11-11
- **Two UI styles:** the current look stays as **Enterprise**, the default for everyone. A new **Soft** style (neumorphism, adapted) is the second.
- **A per-user choice,** in the user menu next to Theme (System / Light / Dark). Not a tenant setting.
- **Guardrails, accepted by the owner after a critique:**
  - interactive controls (buttons, inputs, tabs, selects, the tenant menu) keep a thin edge at 3:1 contrast against their surface, and visible focus rings (WCAG 1.4.11);
  - tables, code and JSON blocks, and the Workflow Studio canvas stay flat, not inset wells, so dense content stays readable;
  - the Swyft red and gold header band stays in both styles;
  - light mode gets the full soft depth; dark mode gets a gentler version, because paired shadows barely show on graphite.
- **Reference:** the owner's explorer canvas, https://claude.ai/artifact/HCVryUagaaBy5U11sGhZ6a ("UI style" set to Neumorphism). Its values, copied below, are a starting point; the guardrails win where they conflict.

## Reference values from the explorer (Neumorphism)
- **Light:** surface `--neu: #E3E8EF`, highlight `--hi: #FFFFFF`, shadow `--lo: #BAC3D0`, soft text `#4C566D`, hairline `rgba(21,27,40,.08)`.
- **Dark:** surface `#1D2129`, highlight `#292E39`, shadow `#101217`, hairline `rgba(255,255,255,.06)`. On the Swyft dark palette, start from the graphite surfaces (`#15181B` and `#0E1012`) and tune.
- **Raised (large):** `7px 7px 16px var(--lo), -7px -7px 16px var(--hi)`. **Raised (small):** `4px 4px 9px var(--lo), -4px -4px 9px var(--hi)`. **Inset:** `inset 4px 4px 9px var(--lo), inset -4px -4px 9px var(--hi)`.
- **Radii:** panels 22px, stat cards and table panels 18px, code 14px, buttons and nav items 12px, small fields 10px.
- **Treatment in the explorer:** the header, sidebar and main area are raised panels; stat cards raised (small); the selected nav item and the tenant field inset; buttons raised (small) with no border; the primary button solid accent. Here the header stays the brand band, and table panels and code stay flat (guardrails).

## Deliverables
- [ ] **Shape and depth tokens:** add tokens for radius (by role), elevation (raised, raised-small, inset, none), control edge, and surface treatment to `frontend/design-tokens/tokens.css`, mapped in Tailwind. Replace hard-coded `rounded-*`, `shadow-*` and border choices in the shared components (`components/ui`, chrome, cards, tables, dialogs) with them. Enterprise must look exactly as it does today after this step; prove it with the style guide and the existing tests.
- [ ] **Style switch:** a `data-style="enterprise|soft"` attribute on `<html>`, independent of `data-theme`, with a Soft token block for light and a gentler one for dark. Stored per user in localStorage (`console.style`) with try/catch, applied before first paint by the inline script in `index.html`, like the theme. Default Enterprise.
- [ ] **User menu:** a Style group (Enterprise / Soft) under Theme, with the same radio-item pattern and keyboard behaviour.
- [ ] **Guardrails in code:** control edges at 3:1, focus rings, flat tables, code and canvas, and the brand band, all enforced in the Soft token block. Extend `frontend/console/scripts/contrast.mjs` to check control edges and text on the Soft surfaces in both modes.
- [ ] **Style guide (`/dev/ui`):** shows both styles in both modes side by side.
- [ ] **Help:** `getting-started.md` describes the Style choice.

## Definition of done
- Enterprise is unchanged (style guide comparison and the existing tests).
- The full Console suite and `npm run build` pass; contrast checks pass for both styles in both modes.
- A browser check of each main area in all four combinations, with notes in the report.
- Every file has a header comment and every function a doc comment, with Steps where there is logic.

## Do not
- Do not change layouts, navigation or behaviour.
- Do not make Soft a tenant setting or the default.
- Do not inset tables, code or the Studio canvas, and do not drop the header band.

## Isolation
- Branch `feat/console-soft-style` from `master`, worktree `C:\wt\soft`, no database, ports 80xx for the dev server and browser checks.
- Status docs not edited on the branch; ready-to-paste blocks in the report.
