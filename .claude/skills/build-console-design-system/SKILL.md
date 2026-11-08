---
name: build-console-design-system
description: Tier 8 — one global look for the Console: shared button, toolbar, tab and page-header styles in a few files, danger styling for destructive actions, and an application header and footer.
---

# Build: Console Design System

## Tier & dependencies
- Tier: 8. It touches every Console page, so it runs with no other Console chunk in flight.
- Depends on: `build-console-module-fixes`, `build-release-console`, `build-studio-run-polish`, `build-queue-operations`, `build-platform-dashboard` (revision)
- Blocks: `build-console-module-tests`, which should test the final markup

## Source of truth
- Owner request, 2026-11-07, recorded below
- `frontend/design-tokens/tokens.css` and `frontend/design-tokens/README.md`: the single token source
- `frontend/console/src/index.css` `@layer components`: shared component classes
- `planning/component-technical-specification.md` §1: Console UX bar

## Owner request (2026-11-07)
- Make the UI more professional.
- Toolbars and tabs look the same on every screen.
- Styles are global, so a change in one file or a few applies across the application.
- Add an application header and footer.
- Delete and cancel buttons use a danger style.

## Current state (2026-11-07)
- **Tokens:** `tokens.css` defines colours, including danger and danger-tint, plus spacing and light and dark themes.
- **Component classes in `index.css`:** `.card`, `.data-table`, `.btn-primary`, `.btn-secondary`, `.btn-danger-text`, `.field-label` and `.field-input`.
- **Inconsistent styling:**
  - Tabs: three pages build tab lists by hand.
  - Toolbars: Studio has a toolbar; other pages lay out ad-hoc button rows.
  - Destructive actions: some confirm dialogs use `btn-primary` for Delete, Cancel run and Archive.
- **Layout:** `AppShell.tsx` renders the left nav and content, with no application header bar or footer.

## Deliverables
- [ ] **Tokens first:** extend `tokens.css` with any missing semantic tokens before using them: surface levels, focus ring, elevation, radius scale, and the header and footer heights. Document each token in the README.
- [ ] **Buttons:** one set of classes covering:
  - `btn-primary`, `btn-secondary`, `btn-ghost`, `btn-danger` (solid, for confirming a destructive action) and `btn-danger-text` (inline);
  - small and icon-only sizes;
  - a visible focus ring and disabled state.
- [ ] **Destructive actions use the danger style:** every confirm for delete, archive, cancel run, reject and roll back. `ConfirmDialog` takes a `tone="danger"` prop, and destructive callers pass it.
- [ ] **Shared components** in `frontend/console/src/components/ui/`, one place each, built only on those classes and tokens:
  - `PageHeader`: title, subtitle, breadcrumbs, right-side actions;
  - `Toolbar` and `ToolbarGroup`;
  - `Tabs`: accessible tablist, keyboard arrows, optional URL-held value;
  - `Button`;
  - `EmptyState`;
  - `Alert`.
- [ ] **Adopt everywhere:** every page uses `PageHeader`, `Toolbar` and `Tabs`, with no hand-built tab lists or ad-hoc toolbars left:
  - Dashboard, Runs, run detail, Approvals, Queues, Assets, Personas, Projects and its tabs, Release Environments and the workflow release page;
  - the Studio toolbar.
- [ ] **Application header:**
  - product name and mark, linked to the Dashboard;
  - the current tenant;
  - an environment badge, Dev, from configuration;
  - the signed-in user's display name with a menu (profile placeholder, sign out);
  - a help link.
- [ ] **Application footer:** product name and version or build (from build-time env), environment, an "all systems" status placeholder that `build-operations-console` will wire later, and a docs link.
- [ ] **Layout:** header, left nav, content and footer in `AppShell`, responsive. Studio keeps its full-height canvas, with the footer outside the canvas area.
- [ ] **Style guide page:** a dev-only route, `/dev/ui`, showing every component and token in light and dark themes, so changes can be reviewed in one place.
- [ ] **Status docs:** update the Console section of `docs/platform-status.md`, and add an entry to `docs/implementation-log.md`.

## Definition of done
- [ ] **No raw colours:** grep finds no raw hex colours or Tailwind palette colours (`bg-red-…`, `text-gray-…` and so on) in `frontend/console/src` outside `tokens.css` and the Tailwind config.
- [ ] **No hand-built tabs or toolbars:** grep finds no hand-built `role="tablist"` or `role="toolbar"` outside `components/ui/`.
- [ ] **Danger tone tested:** a test asserts each destructive confirm uses the danger tone.
- [ ] **Component tests:** for `Tabs` (keyboard, URL value), `Toolbar`, `PageHeader`, `ConfirmDialog` tone, header and footer.
- [ ] **One-file change proven:** changing one token (for example the accent colour) changes buttons, tabs and the header with no other edit. The Architect demonstrates this on the style guide page.
- [ ] **Accessibility:** visible focus, AA contrast for text and buttons in both themes, and a keyboard-only pass of nav, tabs and toolbar.
- [ ] **Builds and tests pass:** `npm run build` and the full Console test suite, run from `frontend/console`, plus the existing browser specs adjusted only for markup.

## Do not
- Do not add a UI component library or a second CSS system. Use Tailwind with the existing tokens.
- Do not change behaviour, routes or permissions. This chunk is presentation only.
- Do not hard-code environment names or the version. Read them from configuration or build env.
- Do not edit backend code.
