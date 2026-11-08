---
name: build-code-viewer
description: Tier 8 — one shared, syntax-highlighted code and JSON viewer used everywhere the Console shows code or data, plus a richer Live config structure view.
---

# Build: Code Viewer

## Tier & dependencies
- Tier: 8
- Depends on: `build-console-design-system`, `build-release-console`
- Blocks: `build-run-visualizer`, whose step-details drawer should use it

## Source of truth
- Owner request, 2026-11-08: Live config looks too plain. Apply colour styles to the Structure and JSON views, and render code formatted in its language (for example, JSON with its colours).
- `frontend/design-tokens/tokens.css`, the token source

## Current state (2026-11-08)
- **Release > workflow > Live config:** Structure shows node rows with monospace key-value pairs. JSON shows plain text.
- **Plain monospace text** is also used for:
  - Studio's View config;
  - run input and output;
  - approval run input and preceding output;
  - JSON assets.

## Deliverables
- [ ] **Syntax tokens:** add syntax-highlighting tokens to `tokens.css` (key, string, number, boolean, null, punctuation, keyword, comment), tuned for AA contrast in light and dark, and documented in the README.
- [ ] **`CodeBlock` component** in `components/ui/`, built on one small, well-known highlighter that loads only the languages used (JSON, plus whatever node settings contain: URLs and expressions, and JavaScript, SQL or C# if present). It provides:
  - line numbers;
  - copy and wrap toggles;
  - collapsible JSON objects and arrays;
  - large values shortened, with "show more";
  - a read-only, accessible label.
- [ ] **`JsonView`:** pretty-prints any JSON value or string, and shows a clear "not valid JSON" fallback.
- [ ] **Live config Structure view:**
  - node cards with coloured type badges, using a single mapping from node type to token;
  - field and value rows using the syntax tokens;
  - URLs shown as links (opening in a new tab, `rel="noopener noreferrer"`);
  - expressions and code in node settings rendered with `CodeBlock`;
  - the start node and terminal nodes marked;
  - edges listed as "from → to (condition)".
- [ ] **Adopt everywhere code or data is shown:** Live config JSON, Studio View config, run detail input and output, the approval review dialog, and asset JSON values. Redaction is unchanged: show exactly what the Gateway returns.
- [ ] **Style guide:** add `CodeBlock` and `JsonView` to `/dev/ui` in both themes.
- [ ] **Status docs and guide:** update `docs/platform-status.md`, `docs/implementation-log.md`, and the user guide (if `build-user-docs` has merged).

## Definition of done
- [ ] **Component tests:** highlighting classes for each JSON token type, collapse and expand, copy, the invalid-JSON fallback, long-value shortening, and URL links with safe `rel`.
- [ ] **No raw colours:** grep finds no raw colours in the new components. Syntax colours come only from tokens.
- [ ] **Bundle size:** a production build check shows the highlighter adds no more than an agreed size (report it), with languages loaded on demand.
- [ ] **Contrast:** AA for every syntax colour on its background in both themes, measured on `/dev/ui`.
- [ ] **Builds and tests pass:** `npm run build` and the full Console suite, run from `frontend/console`.

## Do not
- Do not add a full code editor (Monaco or CodeMirror) for read-only views.
- Do not render values as HTML. Highlighting must escape content.
- Do not un-redact or reformat values in a way that changes their meaning.
