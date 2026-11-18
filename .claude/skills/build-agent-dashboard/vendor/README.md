# Vendored files

<!-- File: README.md. Records third-party files bundled with the agent dashboard so it needs no network at runtime. -->

| File | Source | Version | Licence | Used by |
|---|---|---|---|---|
| `viewer-static.min.js` | https://cdn.jsdelivr.net/gh/jgraph/drawio@v24.7.17/src/main/webapp/js/viewer-static.min.js (draw.io, JGraph Ltd) | v24.7.17 | Apache License 2.0 | The dashboard's Architecture Diagram tab, to render `docs/architecture/swyft-architecture.drawio`. Loaded only when that tab opens. |

**Notes:**
- The dashboard uses its own page tabs and zoom buttons. The viewer's toolbar is never shown, because it would load icons from diagrams.net.
- To upgrade, download the same path at a newer pinned tag, update the table above, and check the tab renders all three pages.
