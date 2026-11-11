---
name: build-console-brand
description: Tier 8 — the Console's own brand, Swyft. A Red & Gold theme in light and dark, bundled fonts, the chip logo with a divider and the name in the header, and a matching favicon, title and sign-in page.
---

# Build: Console Brand (Swyft)

## Tier & dependencies
- Tier: 8
- Depends on: `build-console-design-system` (tokens, shared components, header and footer), `build-tenant-switcher` (current header layout and theme choice), `build-code-viewer` (syntax tokens and the contrast script)
- Runs in parallel with `build-run-step-details`. Fences: this chunk does not touch `src/components/run/**`, run pages, Gateway code or `help/content/runs.md`.

## Source of truth: owner decisions, 2026-11-11
The owner chose these on the theme comparison page (https://claude.ai/artifact/W8fJDwbpN7XadUwdfo3WNK, "Red & Gold", option 6, plus the "Swift" preview renamed Swyft):
- **Product name:** **Swyft**, with the tagline "Agent orchestration". It replaces "Agent Orchestration" everywhere the product names itself.
- **Logo:** the chip mark: a rounded square with two pins on each side and a small branching path inside, drawn in gold. It replaces the "A" tile.
- **Header brand block:** logo, then a thin vertical divider bar, then the name "Swyft". The tagline can show beside it on wide screens.
- **Header band:** red `#D71E28` with a 3px gold rule `#FFCD41` beneath it. **It is the same in light and dark mode.**
- **Light mode:** the Red & Gold palette below.
- **Dark mode:** Control Room's graphite surfaces and greys, gold as the accent, and red only in the header band. Red is not an accent in dark mode.
- **Type:** Public Sans for UI and headings, IBM Plex Mono for code and JSON.
- Theme choice stays System / Light / Dark, with System as the default (since `0fb9d00`).

## Palette (starting values; adjust only to pass contrast, and record any change)
| Token role | Light | Dark |
|---|---|---|
| Page background (`--color-bg`) | `#F7F5F2` | `#0E1012` |
| Surface, raised surface | `#FFFFFF` | `#15181B` (raised a step lighter, e.g. `#1B1F23`) |
| Surface 2 (sidebar, subtle fills) | `#F3F0EC` | `#1A1D21` |
| Ink | `#1B1A19` | `#E6E8EA` |
| Ink soft and muted | `#5E5955` | `#9298A0` |
| Line, border | `#E7E2DC`, `#CFC8C0` | `#262A2F`, `#363B42` |
| Accent (primary buttons, active tab, selected nav) | `#C41A23` on white text | `#E5B83A` with ink `#231A00` |
| Accent text, tint, nav selected fill | `#A8151D`, `#FBE4E5`, `#FCEDEE` | `#EFC85E`, `#33290F`, `#2C2513` |
| Success, tint | `#1E7A4C`, `#DDF0E5` | `#5CC48F`, `#14301F` |
| Danger, tint | `#7A1F1F`, `#F6E1DF` | `#F2A49D`, `#3A1D1A` |
| Warning, tint | `#8A5A00`, `#F7ECD6` | an amber clearly different from the gold accent (start near `#F0A050`), tint `#33230F` |
| Code background | `#F7F5F2` | `#101315` |
| Syntax key, string, number, boolean | `#A8151D`, `#1E6B43`, `#8A5A00`, `#4B3FA8` | `#E9C46A`, `#7FD3A2`, `#F2A07B`, `#A9B5F5` |
| **New:** header band, header ink, header rule | `#D71E28`, `#FFFFFF`, `#FFCD41` | same |
| **New:** brand mark, environment badge on the band | `#FFCD41`; badge `#FFCD41` with ink `#3A2A00` | same |

## Deliverables
- [ ] **Tokens:** set the palette in `frontend/design-tokens/tokens.css` in all three blocks: `:root`/`[data-theme="light"]`, the `prefers-color-scheme: dark` block and `[data-theme="dark"]`. Add header tokens (band, ink, rule, hover fill, mark) and map them in `frontend/console/tailwind.config.*`. Update the file's header comment: the Red & Gold direction replaces the 2026-10-30 azure direction (owner, 2026-11-11). No hex values in components.
- [ ] **Danger versus accent:** in light mode the accent is red, so destructive buttons (`danger` style) must not look like primary buttons. Use a dark-red outline or ghost style for danger, and keep failed statuses recognisable by icon as well as colour. Update the shared button styles once, not per page.
- [ ] **Fonts:** bundle Public Sans (400, 500, 600, 700) and IBM Plex Mono (400, 500) with the Console. Use pinned `@fontsource/*` packages or self-hosted woff2 files, so there are no runtime requests to an outside font service. Set `--font-body`, `--font-display` and `--font-mono`, with fallback stacks.
- [ ] **Header:** `AppHeader` uses the band, rule and header ink tokens. The brand block is the chip logo (an inline SVG component in `components/chrome`, with `aria-hidden` and the name as the accessible text), a 1px divider bar, and "Swyft". The tenant menu, environment badge, Help, user menu and their hover and focus states must read correctly on the red band in both modes; focus rings must be visible on red.
- [ ] **Name:** `productName` in `components/chrome/appInfo.ts` becomes "Swyft", plus a tagline field "Agent orchestration". Update the `<title>` in `index.html`, the footer, the sign-in page heading, and the in-app guide wherever it names the product (`help/content/getting-started.md` and others found by search). Do not rename code namespaces, packages, routes or repo folders.
- [ ] **Favicon:** replace `public/favicon.svg` with the chip mark: gold on a red rounded square, readable at 16px.
- [ ] **Sign-in page:** shows the logo, divider and name, using the same tokens.
- [ ] **Style guide (`/dev/ui`):** shows the new palette, header and both modes.
- [ ] **Contrast:** every text and background pair used meets WCAG AA in both modes: body text, soft text on surfaces, accent buttons, status pills, header ink on the band, the badge on the band, and syntax colours (extend `scripts/syntax-contrast.mjs` or add a token contrast script and include its output in the report).

## Definition of done
- The full Console suite passes (`npx vitest run --root .` from `frontend/console`), and `npm run build` passes. Report the bundle-size change, including fonts.
- Tests updated where they named "Agent Orchestration" (for example the header's "home" link label).
- A check of each main area in both modes (Dashboard, Workflow Studio canvas, Environments, Runs, Approvals, Queues, Projects, Assets, Personas, sign-in), in a browser on an isolated dev server, with screenshots described in the report. Nothing renders as unreadable, and Studio node colours still read on the new surfaces.
- Every file has a header comment and every function a doc comment, with Steps where there is logic.

## Do not
- Do not change layouts, navigation or page behaviour. This chunk is colour, type, name and logo only.
- Do not rename namespaces, assemblies, packages, routes or databases.
- Do not load fonts from Google Fonts or any outside service at run time.
- Do not use red as an accent in dark mode, beyond the header band.

## Isolation
- Branch `feat/console-brand` from current `master`, worktree `C:\wt\brand`. No database needed. Dev server and browser checks on ports 78xx only; never 5173–5180.
- Run `npm ci` in the worktree's `frontend/console` first, and run vitest from an upper-case `C:\` path.
- Status docs (`docs/platform-status.md`, `docs/implementation-log.md`) are not edited on the branch; put ready-to-paste blocks in the report. Help pages are edited on the branch.
