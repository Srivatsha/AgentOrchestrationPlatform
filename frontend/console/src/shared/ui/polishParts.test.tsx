/**
 * File: polishParts.test.tsx
 * Added 2026-11-20 (build-console-polish). Tests of the shared building blocks: the status-line wording for the five states the
 * owner named (nothing saved, draft with unsaved edits, draft saved, draft waiting for a second person, published), the reasons
 * beside Save and Publish, StatusLine (a polite live region with words, not only colour), GuardedButton (enabled, disabled with
 * the reason written out and tied to the button, busy), StickyActionBar (a named group) and Section / CollapsibleSection
 * (labelled regions; the collapsible one is a real disclosure that starts closed).
 */
import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { CollapsibleSection, GuardedButton, Section, StatusLine, StickyActionBar, publishBlockedReason, saveBlockedReason, versionStatus, type VersionStatusInput } from './index';

const BASE: VersionStatusInput = { published: null, draft: null, dirty: false, archived: false, canEdit: true, waitingForOther: false };

describe('versionStatus: the five states', () => {
  it('no draft and nothing published: new, nothing saved', () => {
    expect(versionStatus(BASE)).toEqual({ tone: 'neutral', text: 'New · nothing saved yet' });
    expect(versionStatus({ ...BASE, dirty: true }).text).toBe('New · unsaved. Save to keep it as a draft');
  });

  it('no draft, published v1: your changes become v2 when you save', () => {
    expect(versionStatus({ ...BASE, published: 1 })).toEqual({ tone: 'success', text: 'Published v1 · your changes become v2 when you save' });
    expect(versionStatus({ ...BASE, published: 1, dirty: true })).toEqual({ tone: 'warning', text: 'Published v1 · unsaved changes become v2 when you save' });
  });

  it('draft with unsaved edits', () => {
    expect(versionStatus({ ...BASE, published: 1, draft: 2, dirty: true })).toEqual({ tone: 'warning', text: 'Draft v2 · unsaved changes' });
  });

  it('draft saved: says whether a published version stays live', () => {
    expect(versionStatus({ ...BASE, published: 1, draft: 2 })).toEqual({ tone: 'info', text: 'Draft v2 saved · v1 stays published until this is published' });
    expect(versionStatus({ ...BASE, draft: 1 }).text).toBe('Draft v1 saved · not published yet');
  });

  it('draft waiting for a second person (the server asked for a different publisher)', () => {
    expect(versionStatus({ ...BASE, published: 1, draft: 2, waitingForOther: true })).toEqual({ tone: 'warning', text: 'Draft v2 · waiting for approval by someone else' });
    // Unsaved edits take precedence: the saved draft is no longer what would be published.
    expect(versionStatus({ ...BASE, published: 1, draft: 2, waitingForOther: true, dirty: true }).text).toBe('Draft v2 · unsaved changes');
  });

  it('archived and view-only states are neutral and say nothing can be changed or that it is view only', () => {
    expect(versionStatus({ ...BASE, published: 3, archived: true }).text).toBe('Archived · v3 stays readable, nothing can be changed');
    expect(versionStatus({ ...BASE, published: 3, canEdit: false }).text).toBe('Published v3 · view only');
    expect(versionStatus({ ...BASE, draft: 2, canEdit: false }).text).toBe('Draft v2 · view only');
  });

  it('never shows internal words', () => {
    const texts = [BASE, { ...BASE, published: 1 }, { ...BASE, draft: 2 }, { ...BASE, published: 1, draft: 2, waitingForOther: true }].map((i) => versionStatus(i).text).join(' ');
    expect(texts).not.toMatch(/revision|definition version|manifest|row version|copy of version/i);
  });
});

describe('reasons beside Save and Publish', () => {
  it('Save is blocked only when nothing changed', () => {
    expect(saveBlockedReason(false)).toBe('No changes to save');
    expect(saveBlockedReason(true)).toBeNull();
  });

  it('Publish is blocked by unsaved changes first, then by having no draft', () => {
    expect(publishBlockedReason(true, true)).toMatch(/Save your changes first/);
    expect(publishBlockedReason(false, false)).toMatch(/Nothing to publish yet/);
    expect(publishBlockedReason(true, false)).toBeNull();
  });
});

describe('StatusLine', () => {
  it('is a polite live region that carries the sentence and the tone', () => {
    render(<StatusLine tone="warning">Draft v2 · unsaved changes</StatusLine>);
    const line = screen.getByRole('status');
    expect(line).toHaveTextContent('Draft v2 · unsaved changes');
    expect(line).toHaveAttribute('data-tone', 'warning');
  });
});

describe('GuardedButton and StickyActionBar', () => {
  it('enabled: calls the handler', () => {
    const onClick = vi.fn();
    render(<GuardedButton onClick={onClick}>Save draft</GuardedButton>);
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(onClick).toHaveBeenCalledTimes(1);
  });

  it('disabled with a reason: shows the reason as text, ties it to the button, and does not call the handler', () => {
    const onClick = vi.fn();
    render(
      <GuardedButton onClick={onClick} disabledReason="No changes to save">
        Save draft
      </GuardedButton>,
    );
    const button = screen.getByRole('button', { name: 'Save draft' });
    expect(button).toBeDisabled();
    expect(screen.getByText('No changes to save')).toBeVisible();
    expect(button).toHaveAccessibleDescription('No changes to save');
    expect(button).toHaveAttribute('title', 'No changes to save');
    fireEvent.click(button);
    expect(onClick).not.toHaveBeenCalled();
  });

  it('busy: disabled, aria-busy, shows the busy label, and no reason text', () => {
    render(
      <GuardedButton busy busyLabel="Saving..." disabledReason="ignored while busy">
        Save draft
      </GuardedButton>,
    );
    const button = screen.getByRole('button', { name: 'Saving...' });
    expect(button).toBeDisabled();
    expect(button).toHaveAttribute('aria-busy', 'true');
    expect(screen.queryByText('ignored while busy')).toBeNull();
  });

  it('the bar is a named group with its note', () => {
    render(
      <StickyActionBar label="Agent actions" note="You have unsaved changes.">
        <GuardedButton>Save draft</GuardedButton>
      </StickyActionBar>,
    );
    const group = screen.getByRole('group', { name: 'Agent actions' });
    expect(group).toHaveTextContent('You have unsaved changes.');
    // The wrapper keeps the bar on screen AND reserves its own space (margin above, padding below, opaque backdrop), so it never covers the last section.
    const wrapper = group.parentElement as HTMLElement;
    expect(wrapper.className).toContain('sticky');
    expect(wrapper).toHaveAttribute('data-reserves-space', 'true');
    expect(wrapper.className).toMatch(/\bmt-4\b/);
    expect(wrapper.className).toMatch(/\bpb-4\b/);
  });

  it('a long disabled reason wraps instead of widening the bar', () => {
    render(<GuardedButton disabledReason="A rather long reason that has to wrap onto several lines inside the bar">Publish</GuardedButton>);
    expect(screen.getByText(/A rather long reason/).className).toContain('break-words');
  });
});

describe('Section and CollapsibleSection', () => {
  it('Section is a region named by its heading', () => {
    render(
      <Section title="Basics" description="Who this agent is.">
        <p>body</p>
      </Section>,
    );
    expect(screen.getByRole('region', { name: 'Basics' })).toHaveTextContent('Who this agent is.');
    expect(screen.getByRole('heading', { name: 'Basics' })).toBeInTheDocument();
  });

  it('CollapsibleSection starts closed (a details element without open) and opens when asked', () => {
    const { container, rerender } = render(
      <CollapsibleSection title="Version history" summary="3 versions">
        <p>rows</p>
      </CollapsibleSection>,
    );
    expect(container.querySelector('details')).not.toHaveAttribute('open');
    expect(screen.getByText('3 versions')).toBeInTheDocument();
    rerender(
      <CollapsibleSection title="Version history" defaultOpen>
        <p>rows</p>
      </CollapsibleSection>,
    );
    expect(container.querySelector('details')).toHaveAttribute('open');
  });
});
