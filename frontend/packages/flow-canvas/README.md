# flow-canvas

A small, reusable node-and-edge canvas for React. Private to this repository for now (not published).

## What it does
- Draws nodes you render yourself and **right-angle edges with rounded corners** from the side of a node that faces the flow (straight, one bend, or two bends through the midpoint). Loop-closing edges are routed underneath the flow.
- Arrowheads aligned with the last segment, an optional label per edge, selection, marquee, node drag (the whole selection moves), drag-to-connect and edge reconnect, keyboard focus (Enter or Space selects).
- Zoom: Ctrl/Cmd+wheel and trackpad pinch zoom toward the pointer (`useWheelZoom`); a plain wheel scrolls, Shift+wheel scrolls sideways.
- A dot grid drawn in canvas units (so it pans and zooms with the content) and a remembered on/off choice (`useDotsPreference`).
- A minimap (`FlowMinimap`) and the geometry helpers behind fit, centre-on-node and nudge.

It **never saves or fetches anything**. It reports intent (select, move, connect, reconnect, zoom) and the host decides what that means.

Known limit: no obstacle avoidance. A line is routed from its two ports only and can pass behind a node between them. The routing lives in one function, `routeEdge`, so another style can be added beside it later.

## Rules for this package
- Import everything through `src/index.ts`. Nothing under `src` may import from the host application (`@/`, `console/`, API clients, design-token files). A test (`boundary.test.ts`) fails on a forbidden import.
- Colours come from props or from CSS variables with defaults: `--flow-accent`, `--flow-accent-tint`, `--flow-surface`, `--flow-edge-color`, `--flow-edge-muted`, `--flow-dot-color`, `--flow-minimap-*`, `--flow-font`, `--flow-label-size`.
- React is a peer dependency; there are no other runtime dependencies.

## Props (FlowCanvas)
| Prop | Meaning |
| --- | --- |
| `nodes` | `{ id, position, shape: 'rect' \| 'diamond' \| 'circle', ariaLabel, className?, attributes? }[]` |
| `edges` | `{ id, from, to, loop?, runState?: 'taken' \| 'untaken' }[]` |
| `renderNode(context)` | Draws one node's body in node-local coordinates (0,0 = top-left, 200 x 64). |
| `edgeStyle(edge)` | `{ label?, labelPosition?, color?, labelColor?, dashed?, width?, sourcePort?, targetPort?, ariaLabel? }` |
| `direction`, `zoom` | `'horizontal' \| 'vertical'`; the zoom factor (1 = 100%). |
| `selectedNodeIds`, `selectedEdgeId` | Selection, owned by the host. |
| `canDrop(gesture, nodeId)` | Whether a connect or reconnect may end on that node. |
| `onSelectNode`, `onSelectEdge`, `onSetNodeSelection`, `onClearSelection`, `onConnect`, `onReconnect`, `onMoveNodes` | Intent callbacks. |
| `readOnly`, `showDots`, `dotColor`, `defs`, `children` | Run view, dot grid, SVG defs for node drawings, overlay content. |

## Minimal example
```tsx
import { useRef, useState } from 'react';
import { FlowCanvas, useWheelZoom } from 'flow-canvas'; // the host maps this name to src/index.ts

function Example() {
  const scroller = useRef<HTMLDivElement>(null);
  const [zoom, setZoom] = useState(1);
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  useWheelZoom({ viewportRef: scroller, zoom, onZoomChange: setZoom, minZoom: 0.4, maxZoom: 2 });
  return (
    <div ref={scroller} style={{ overflow: 'auto', height: 400 }}>
      <FlowCanvas
        ariaLabel="Example"
        direction="horizontal"
        zoom={zoom}
        nodes={[
          { id: 'a', position: { x: 40, y: 40 }, shape: 'rect', ariaLabel: 'A' },
          { id: 'b', position: { x: 280, y: 150 }, shape: 'rect', ariaLabel: 'B' },
        ]}
        edges={[{ id: 'a-b', from: 'a', to: 'b' }]}
        renderNode={({ id, width, height }) => (
          <rect width={width} height={height} rx={8} fill="#fff" stroke="#334155" />
        )}
        edgeStyle={() => ({})}
        selectedNodeIds={selected}
        selectedEdgeId={null}
        onSelectNode={(id) => setSelected(new Set([id]))}
        onSelectEdge={() => undefined}
        onSetNodeSelection={(ids) => setSelected(new Set(ids))}
        onClearSelection={() => setSelected(new Set())}
        onConnect={() => undefined}
        onReconnect={() => undefined}
        onMoveNodes={() => undefined}
        showDots
      />
    </div>
  );
}
```
