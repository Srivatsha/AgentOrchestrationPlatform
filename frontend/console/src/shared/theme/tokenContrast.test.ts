/**
 * File: tokenContrast.test.ts
 * Added 2026-11-20 (build-console-polish). The accessibility contrast check as a test, so a token edit that breaks it fails the build:
 * every text pair the Console paints is at least 4.5:1 (WCAG 2.1 AA) and every control edge and focus ring is at least 3:1 (WCAG
 * 1.4.11), in BOTH themes, measured from the one token file (design-tokens/tokens.css). It also proves the new disabled look is a
 * different colour from an enabled control (not just faded), and that the system-dark block matches the explicit dark block.
 * `node scripts/contrast.mjs` prints the full table of every pair with its ratio.
 */
/// <reference types="node" />
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";

/** The one token file, read as plain text (Vitest does not process CSS imports, so a ?raw import would be empty). */
const text = readFileSync(
  join(process.cwd(), "..", "design-tokens", "tokens.css"),
  "utf8",
)
  .split("\r\n")
  .join("\n");

/** Returns the declarations of the block that follows the first occurrence of a selector text. */
function block(selector: string): string {
  const start = text.indexOf("{", text.indexOf(selector));
  return text.slice(start + 1, text.indexOf("}", start));
}

/** Parses `--color-name: #RRGGBB;` declarations into a map keyed by the name without the `color-` prefix. */
function vars(body: string): Record<string, string> {
  const out: Record<string, string> = {};
  for (const m of body.matchAll(
    /--color-([a-z0-9-]+):\s*(#[0-9A-Fa-f]{6})\s*;/g,
  ))
    out[m[1]] = m[2].toUpperCase();
  return out;
}

const light = vars(block(':root,\n[data-theme="light"]'));
const dark = {
  ...light,
  ...vars(block(':root[data-theme="dark"],\n[data-theme="dark"]')),
};
const systemDark = {
  ...light,
  ...vars(block('  :root:not([data-theme="light"])')),
};

/** Relative luminance of a #RRGGBB colour. */
function luminance(hex: string): number {
  const c = [1, 3, 5]
    .map((i) => parseInt(hex.slice(i, i + 2), 16) / 255)
    .map((v) => (v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
  return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
}

/** The WCAG contrast ratio of two colours. */
export function ratio(a: string, b: string): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
}

const SURFACES = ["bg", "surface", "surface-2", "section-head"];

describe.each([
  ["light", light],
  ["dark", dark],
])("%s theme contrast", (_name, t) => {
  it("body, soft and muted text are at least 4.5:1 on every surface", () => {
    for (const surface of SURFACES)
      for (const ink of ["ink", "ink-soft", "ink-muted"])
        expect(
          ratio(t[ink], t[surface]),
          `${ink} on ${surface}`,
        ).toBeGreaterThanOrEqual(4.5);
  });

  it("the primary button label, the accent text (links, active tab) and the status colours are at least 4.5:1", () => {
    expect(
      ratio(t["accent-ink"], t["accent"]),
      "primary button",
    ).toBeGreaterThanOrEqual(4.5);
    for (const surface of ["bg", "surface", "section-head"])
      expect(
        ratio(t["accent-text"], t[surface]),
        `accent-text on ${surface}`,
      ).toBeGreaterThanOrEqual(4.5);
    for (const tone of ["success", "danger", "warning", "info"]) {
      expect(
        ratio(t[tone], t[`${tone}-tint`]),
        `${tone} on its tint`,
      ).toBeGreaterThanOrEqual(4.5);
      expect(
        ratio(t["ink"], t[`${tone}-tint`]),
        `ink on ${tone}-tint (status line, alert)`,
      ).toBeGreaterThanOrEqual(4.5);
    }
  });

  it("tabs: the selected page tab label (accent-ink on accent, also on accent-hover) and the unselected / hovered / section tab labels are at least 4.5:1", () => {
    expect(
      ratio(t["accent-ink"], t["accent"]),
      "selected page tab",
    ).toBeGreaterThanOrEqual(4.5);
    expect(
      ratio(t["accent-ink"], t["accent-hover"]),
      "selected page tab, hovered",
    ).toBeGreaterThanOrEqual(4.5);
    expect(
      ratio(t["ink-soft"], t["surface-2"]),
      "unselected page tab on the track",
    ).toBeGreaterThanOrEqual(4.5);
    expect(
      ratio(t["ink"], t["surface"]),
      "hovered page tab, selected section tab",
    ).toBeGreaterThanOrEqual(4.5);
    expect(
      ratio(t["ink-soft"], t["bg"]),
      "unselected section tab",
    ).toBeGreaterThanOrEqual(4.5);
  });

  it("the border of every form control, secondary button and checkbox is at least 3:1 on every surface", () => {
    for (const surface of SURFACES)
      expect(
        ratio(t["control-border"], t[surface]),
        `control-border on ${surface}`,
      ).toBeGreaterThanOrEqual(3);
  });

  it("the focus ring and the active-tab underline (the accent) are at least 3:1 on the page and on cards", () => {
    for (const surface of ["bg", "surface", "surface-2"])
      expect(
        ratio(t["accent"], t[surface]),
        `accent on ${surface}`,
      ).toBeGreaterThanOrEqual(3);
  });

  it("a disabled control is a different colour from an enabled one and its label stays legible (3:1)", () => {
    expect(
      ratio(t["disabled-bg"], t["surface"]),
      "disabled fill against an enabled fill",
    ).toBeGreaterThan(1.05);
    expect(t["disabled-bg"]).not.toBe(t["surface"]);
    expect(
      ratio(t["disabled-ink"], t["disabled-bg"]),
      "disabled label",
    ).toBeGreaterThanOrEqual(3);
  });

  it("the persona matrix pairs hold: grant badge, muted dot, chips, group header, row and column hover, checkbox edge and check", () => {
    const rows: string[] = [];
    const check = (fg: string, bg: string, min: number, what: string): void => {
      const r = ratio(t[fg], t[bg]);
      rows.push(`${what}: ${fg}/${bg} ${r.toFixed(2)}`);
      expect(r, what).toBeGreaterThanOrEqual(min);
    };
    check("success", "success-tint", 4.5, "grant check on its badge");
    for (const b of ["surface", "surface-2", "row-hover"])
      check("ink-muted", b, 4.5, `muted dot / code text on ${b}`);
    for (const b of ["surface", "surface-2", "row-hover"])
      check("ink-muted", b, 3, `muted dot graphic on ${b}`);
    check("ink-soft", "surface-2", 4.5, "Tenant chip text");
    check("accent-text", "accent-tint", 4.5, "Project chip text");
    check("ink", "group-head", 4.5, "group header text on its tint");
    check("ink", "surface", 4.5, "count chip text on its fill");
    check("ink", "row-hover", 4.5, "row text on hover fill");
    for (const b of ["surface", "surface-2"])
      check("control-border", b, 3, `checkbox edge on ${b}`);
    check("accent-ink", "accent", 4.5, "check on the checked fill");
    expect(rows.length).toBeGreaterThan(10);
  });
});

describe("theme blocks", () => {
  it("the system-dark block and the explicit dark block declare the same colours", () => {
    expect(systemDark).toEqual(dark);
  });

  it("prints the ratios for the record", () => {
    const rows = ["ink", "ink-soft", "ink-muted"].map(
      (k) =>
        `${k}/surface light ${ratio(light[k], light["surface"]).toFixed(2)} dark ${ratio(dark[k], dark["surface"]).toFixed(2)}`,
    );
    rows.push(
      `control-border/surface light ${ratio(light["control-border"], light["surface"]).toFixed(2)} dark ${ratio(dark["control-border"], dark["surface"]).toFixed(2)}`,
    );
    rows.push(
      `accent/surface (focus ring) light ${ratio(light["accent"], light["surface"]).toFixed(2)} dark ${ratio(dark["accent"], dark["surface"]).toFixed(2)}`,
    );
    expect(rows.length).toBe(5);
  });
});
