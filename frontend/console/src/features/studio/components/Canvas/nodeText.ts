// File: nodeText.ts
// Where the words of a node go, and how much of them fits (owner request, 2026-11-29: long step names overflowed their
// boxes and the decision diamond). Pure functions in node-local coordinates (0,0 is the node's top-left), so a unit test
// can check that no line of text leaves its box and NodeShape only has to draw what these return.
//
// Rules: a task card shows its title on at most 2 lines and its subtitle on 1, each cut with an ellipsis; a decision shows its
// title inside the diamond (one line plus the rule line, or two title lines when the title is long), fitted to the diamond's
// width at each line's height; a parallel gateway shows one short line; a terminal (end) circle is too small for words, so its
// caption sits outside it (below in vertical layout, above in horizontal layout, away from the lines that enter it). The full
// text is always kept for the tooltip and the screen-reader name. Widths are estimates (see flow-canvas textFit.ts).

import { NODE_HEIGHT, NODE_WIDTH, SMALL_CHAR_WIDTH, TITLE_CHAR_WIDTH, estimateWidth, fitLines, type LayoutDirection, type Rect } from '@flow-canvas';

/** One drawn line of text. */
export interface TextLine {
  readonly text: string;
  /** Baseline, in node-local coordinates (the text is centred on the node's middle). */
  readonly y: number;
  /** Estimated width of the line. */
  readonly width: number;
  /** The box the line occupies (estimated), for tests and for clearing lines. */
  readonly box: Rect;
}

/** The words of a task card. */
export interface CardTextLayout {
  readonly title: readonly TextLine[];
  readonly subtitle?: TextLine;
  /** True when the title or subtitle was cut. */
  readonly truncated: boolean;
}

/** The words of a decision diamond. */
export interface DecisionTextLayout {
  readonly title: readonly TextLine[];
  /** Absent when the title takes two lines (the rule is then in the tooltip and the accessible name only). */
  readonly rule?: TextLine;
  readonly truncated: boolean;
}

/** The caption of a terminal node, drawn outside its circle. */
export interface CaptionLayout {
  readonly lines: readonly TextLine[];
  /** One box around the caption, in node-local coordinates (lines and the canvas keep clear of it). */
  readonly box: Rect;
  readonly truncated: boolean;
}

/** Width available to a task card's text: the box less the icon badge (left) and run badge (right). */
export const CARD_TEXT_WIDTH = 160;
/** Padding kept between diamond text and the diamond's edge. */
const DIAMOND_PAD = 8;
/** Height of the title font above its baseline, and below it, in canvas units (14px and 12px text). */
const ASCENT = { title: 11, small: 10 } as const;
const DESCENT = { title: 3, small: 3 } as const;

/** Builds a text line with its estimated box. */
function line(text: string, y: number, size: 'title' | 'small'): TextLine {
  const width = estimateWidth(text, size === 'title' ? TITLE_CHAR_WIDTH : SMALL_CHAR_WIDTH);
  return { text, y, width, box: { x: (NODE_WIDTH - width) / 2, y: y - ASCENT[size], width, height: ASCENT[size] + DESCENT[size] } };
}

/**
 * The width of the diamond (200 wide, 64 high) at a text line, less padding: the narrowest chord over the line's height.
 * @param baseline The line's baseline.
 * @param size The text size.
 * @returns The width the line may use.
 */
export function diamondChord(baseline: number, size: 'title' | 'small'): number {
  const top = baseline - ASCENT[size];
  const bottom = baseline + DESCENT[size];
  const far = Math.max(Math.abs(top - NODE_HEIGHT / 2), Math.abs(bottom - NODE_HEIGHT / 2));
  return Math.max(0, NODE_WIDTH * (1 - far / (NODE_HEIGHT / 2)) - DIAMOND_PAD);
}

/**
 * Lays out the text of a task card.
 * @param label The step's name.
 * @param subLabel The line under it, if any.
 * @returns The lines to draw.
 * @remarks Steps: fit the title to 2 lines of CARD_TEXT_WIDTH and the subtitle to 1; with no subtitle the title is centred, with one the pair is centred (a 2-line title and a subtitle take the full height).
 */
export function cardTextLayout(label: string, subLabel?: string): CardTextLayout {
  const title = fitLines(label, 2, CARD_TEXT_WIDTH, TITLE_CHAR_WIDTH);
  const sub = subLabel ? fitLines(subLabel, 1, CARD_TEXT_WIDTH + 8, SMALL_CHAR_WIDTH) : undefined;
  const two = title.lines.length === 2;
  const baselines = sub ? (two ? [24, 40] : [27]) : two ? [29, 45] : [NODE_HEIGHT / 2 + 5];
  return {
    title: title.lines.map((t, i) => line(t, baselines[i], 'title')),
    subtitle: sub ? line(sub.lines[0], two ? 56 : 46, 'small') : undefined,
    truncated: title.truncated || (sub?.truncated ?? false),
  };
}

/**
 * Lays out the text of a decision diamond.
 * @param label The decision's name.
 * @param rule The rule as one line, or undefined.
 * @returns The lines to draw, each fitted to the diamond's width at its height.
 * @remarks Steps: try the title on one line (above the middle) with the rule under it; if the title does not fit one line, use two title lines and leave the rule to the tooltip.
 */
export function decisionTextLayout(label: string, rule?: string): DecisionTextLayout {
  const oneWidth = diamondChord(29, 'small');
  const one = fitLines(label, 1, oneWidth, SMALL_CHAR_WIDTH);
  if (!one.truncated) {
    const ruleFit = rule ? fitLines(rule, 1, diamondChord(44, 'small'), SMALL_CHAR_WIDTH) : undefined;
    return { title: [line(one.lines[0], 29, 'small')], rule: ruleFit ? line(ruleFit.lines[0], 44, 'small') : undefined, truncated: ruleFit?.truncated ?? false };
  }
  const two = fitLines(label, 2, [diamondChord(26, 'small'), diamondChord(39, 'small')], SMALL_CHAR_WIDTH);
  return { title: two.lines.map((t, i) => line(t, i === 0 ? 26 : 39, 'small')), truncated: two.truncated || rule !== undefined };
}

/**
 * Lays out the one line of a parallel gateway.
 * @param label The gateway's name.
 * @returns The line, fitted to the diamond below its plus.
 */
export function gatewayTextLayout(label: string): TextLine & { truncated: boolean } {
  const fit = fitLines(label, 1, diamondChord(46, 'small'), SMALL_CHAR_WIDTH);
  return { ...line(fit.lines[0], 46, 'small'), truncated: fit.truncated };
}

/**
 * Lays out a terminal node's caption outside its circle.
 * @param label The end step's name.
 * @param direction Which way the flow reads: below the circle in vertical layout, above it in horizontal layout.
 * @returns Up to 2 lines and the box round them.
 * @remarks Steps: fit the name to 2 lines of the node's width; vertical layout puts the first baseline just under the circle; horizontal layout puts the last baseline just above it.
 */
export function terminalCaptionLayout(label: string, direction: LayoutDirection): CaptionLayout {
  const fit = fitLines(label, 2, NODE_WIDTH - 8, SMALL_CHAR_WIDTH);
  const pitch = 14;
  const first = direction === 'vertical' ? NODE_HEIGHT + 14 : -6 - pitch * (fit.lines.length - 1);
  const lines = fit.lines.map((t, i) => line(t, first + i * pitch, 'small'));
  const left = Math.min(...lines.map((l) => l.box.x));
  const right = Math.max(...lines.map((l) => l.box.x + l.box.width));
  const top = Math.min(...lines.map((l) => l.box.y));
  const bottom = Math.max(...lines.map((l) => l.box.y + l.box.height));
  return { lines, box: { x: left, y: top, width: right - left, height: bottom - top }, truncated: fit.truncated };
}
