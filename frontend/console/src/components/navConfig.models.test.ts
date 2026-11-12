/**
 * File: navConfig.models.test.ts
 * Added 2026-11-12 (build-llm-provider-settings). Configure > Models sits in the Configure group beside
 * Projects, Assets and Personas, and shows only to users holding llm.settings.manage.
 */
import { describe, expect, it } from 'vitest';
import { NAV_GROUPS } from './navConfig';
import { visibleNavGroups } from './navVisibility';

/** The link labels of the Configure group for the given codes. */
function configureLabels(codes: string[]): string[] {
  return visibleNavGroups(NAV_GROUPS, codes).find((g) => g.key === 'configure')!.items.map((i) => i.label);
}

describe('Configure > Models nav entry', () => {
  it('is in the Configure group after Personas', () => {
    expect(configureLabels(['llm.settings.manage'])).toEqual(['Projects', 'Assets', 'Personas', 'Models']);
  });

  it('is hidden without llm.settings.manage', () => {
    expect(configureLabels([])).toEqual(['Projects', 'Assets', 'Personas']);
  });
});
