/**
 * File: calculateHelp.test.ts
 * Added 2026-11-30 (build-calculate-step). Proves the Workflow Studio help page has the Calculate section: it is a heading of the page, gives the four worked examples
 * (price variance, received sum, short quantity, days to resolve), names the alias styles (plain, C#, Excel, LINQ), the exact-number and failure rules, the run page table
 * and the Decision "Another value from the run" option, and that the Runs page points at it. Every example line in the help also parses with the TypeScript engine, so the
 * help can never show a line the Console would refuse.
 */
import { describe, expect, it } from 'vitest';
import { parseExpressions } from '@/features/studio/domain/calculate/engine';
import { findGuidePage } from './guide';

describe('Calculate help', () => {
  const page = findGuidePage('workflow-studio')!;

  it('is a section of the Workflow Studio page with the examples and the rules', () => {
    expect(page.headings.map((h) => h.id)).toContain('calculate-work-out-values');
    const md = page.markdown;
    for (const text of ['Price variance.', 'Received sum.', 'Short quantity.', 'Days to resolve.', 'C# style:', 'Excel style:', 'LINQ style:', 'Plain:', 'Numbers are exact.', 'A failing line stops the step', 'Another value from the run', 'Calculated values', 'On error']) {
      expect(md).toContain(text);
    }
  });

  it('every example block in the help is valid Calculate text', () => {
    const section = page.markdown.replace(/\r\n/g, '\n').split('## Calculate: work out values')[1]!.split('\n## ')[0]!;
    const blocks = [...section.matchAll(/```\n([\s\S]*?)```/g)].map((m) => m[1]!.replace(/^ {2}/gm, ''));
    expect(blocks).toHaveLength(4);
    for (const block of blocks) {
      const result = parseExpressions(block);
      // The step names the examples use before their block (received, ...) are not defined inside one block, so only
      // an unknown name on those lines is allowed; any other problem is a mistake in the help.
      const problems = result.diagnostics.filter((d) => d.error && d.error.code !== 'UnknownName');
      expect(problems).toEqual([]);
    }
  });

  it('the Runs page mentions the Calculate results table', () => {
    expect(findGuidePage('runs')!.markdown).toContain('Calculated values');
  });
});
