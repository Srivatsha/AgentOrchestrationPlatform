/**
 * File: StyleGuidePage.tsx
 * The dev-only style guide at `/dev/ui` (registered in `router.tsx` only when
 * `import.meta.env.DEV`, so it is not part of a production build). It shows every shared token and
 * component twice, once in a forced-light region and once in a forced-dark region, side by side,
 * using the scoped `[data-theme]` selectors in `tokens.css`. To prove the one-file rule, edit one
 * token (for example `--color-accent`) and watch buttons, tabs, the header mark and the focus ring
 * change together with no other edit. It needs no session, API or database.
 */
import { useState, type ReactNode } from 'react';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { AppFooter } from '../../components/chrome/AppFooter';
import { AppHeaderView } from '../../components/chrome/AppHeader';
import { readAppInfo } from '../../components/chrome/appInfo';
import { IconInbox, IconPlus, IconTrash } from '../../components/icons';
import { Alert } from '../../components/ui/Alert';
import { Button } from '../../components/ui/Button';
import { EmptyState } from '../../components/ui/EmptyState';
import { PageHeader } from '../../components/ui/PageHeader';
import { Tabs } from '../../components/ui/Tabs';
import { Toolbar, ToolbarGroup } from '../../components/ui/Toolbar';

/** Every colour token with its Tailwind background class (written out in full so Tailwind sees each). */
const COLOR_TOKENS: ReadonlyArray<{ name: string; swatch: string }> = [
  { name: 'bg', swatch: 'bg-bg' },
  { name: 'surface', swatch: 'bg-surface' },
  { name: 'surface-2', swatch: 'bg-surface-2' },
  { name: 'surface-raised', swatch: 'bg-surface-raised' },
  { name: 'ink', swatch: 'bg-ink' },
  { name: 'ink-soft', swatch: 'bg-ink-soft' },
  { name: 'ink-muted', swatch: 'bg-ink-muted' },
  { name: 'line', swatch: 'bg-line' },
  { name: 'border', swatch: 'bg-border' },
  { name: 'accent', swatch: 'bg-accent' },
  { name: 'accent-hover', swatch: 'bg-accent-hover' },
  { name: 'accent-tint', swatch: 'bg-accent-tint' },
  { name: 'success', swatch: 'bg-success' },
  { name: 'success-tint', swatch: 'bg-success-tint' },
  { name: 'warning', swatch: 'bg-warning' },
  { name: 'warning-tint', swatch: 'bg-warning-tint' },
  { name: 'danger', swatch: 'bg-danger' },
  { name: 'danger-hover', swatch: 'bg-danger-hover' },
  { name: 'danger-tint', swatch: 'bg-danger-tint' },
];

/** A titled block inside a themed region. */
function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="flex flex-col gap-3 border-t border-line pt-4">
      <h2 className="font-display text-lg font-semibold">{title}</h2>
      {children}
    </section>
  );
}

/**
 * Every token and component, rendered inside one themed region.
 * @remarks
 * Steps: render tokens (colours, type, radius, elevation), then each component with its variants and
 * states, then the header and footer views; the confirm dialogs open from buttons so both tones can be seen.
 */
function Samples() {
  const [dialog, setDialog] = useState<'default' | 'danger' | null>(null);
  const [tab, setTab] = useState('overview');
  const info = readAppInfo();
  return (
    <div className="flex flex-col gap-6">
      <Section title="Colour tokens">
        <ul className="grid grid-cols-2 gap-2 sm:grid-cols-3">
          {COLOR_TOKENS.map((t) => (
            <li key={t.name} className="flex items-center gap-2 text-xs text-ink-soft">
              <span className={`h-6 w-10 flex-none rounded-sm border border-border ${t.swatch}`} aria-hidden="true" />
              {t.name}
            </li>
          ))}
        </ul>
      </Section>

      <Section title="Type, radius, elevation">
        <p className="font-display text-2xl">Display 2xl</p>
        <p className="text-lg">Large text</p>
        <p className="text-base">Base text, with <span className="text-ink-soft">soft</span> and <span className="text-ink-muted">muted</span> variants</p>
        <p className="text-sm">Small text</p>
        <p className="text-xs">Extra small text</p>
        <p className="font-mono text-sm">Monospace 0123</p>
        <div className="flex flex-wrap gap-3">
          <div className="rounded-sm border border-line bg-surface p-3 text-xs shadow-sm">radius sm, shadow sm</div>
          <div className="rounded-md border border-line bg-surface-raised p-3 text-xs shadow-md">radius md, shadow md</div>
          <div className="rounded-lg border border-line bg-surface-raised p-3 text-xs shadow-lg">radius lg, shadow lg</div>
        </div>
      </Section>

      <Section title="Buttons">
        <div className="flex flex-wrap items-center gap-2">
          <Button variant="primary">Primary</Button>
          <Button variant="secondary">Secondary</Button>
          <Button variant="ghost">Ghost</Button>
          <Button variant="danger">Danger</Button>
          <Button variant="danger-text">Danger text</Button>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Button variant="primary" size="sm">Small primary</Button>
          <Button variant="secondary" size="sm">Small secondary</Button>
          <Button variant="primary" size="icon" aria-label="Add"><IconPlus size={16} /></Button>
          <Button variant="ghost" size="icon-sm" aria-label="Delete"><IconTrash size={14} /></Button>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Button variant="primary" disabled>Disabled primary</Button>
          <Button variant="secondary" disabled>Disabled secondary</Button>
          <Button variant="danger" disabled>Disabled danger</Button>
        </div>
      </Section>

      <Section title="Toolbar">
        <Toolbar label="Sample toolbar">
          <ToolbarGroup label="Primary actions">
            <Button variant="primary" size="sm"><IconPlus size={14} /> New</Button>
            <Button size="sm">Refresh</Button>
          </ToolbarGroup>
          <ToolbarGroup label="Danger actions">
            <Button variant="danger-text">Delete</Button>
          </ToolbarGroup>
        </Toolbar>
      </Section>

      <Section title="Tabs">
        <Tabs
          label="Sample tabs"
          value={tab}
          onChange={setTab}
          tabs={[
            { id: 'overview', label: 'Overview' },
            { id: 'runs', label: 'Runs', count: 12 },
            { id: 'settings', label: 'Settings' },
            { id: 'locked', label: 'Locked', disabled: true },
          ]}
        >
          {(id) => <p className="text-sm text-ink-soft">Panel for the {id} tab.</p>}
        </Tabs>
      </Section>

      <Section title="Page header">
        <PageHeader
          title="Run history"
          subtitle="Every run in this project, newest first."
          breadcrumbs={[{ label: 'Execution', to: '/runs' }, { label: 'Runs' }]}
          actions={<Button variant="primary"><IconPlus size={16} /> Start run</Button>}
          className="mb-0"
        />
      </Section>

      <Section title="Alerts">
        <Alert tone="info" title="Information">A neutral note about what is happening.</Alert>
        <Alert tone="success" title="Saved">The change was saved.</Alert>
        <Alert tone="warning" title="Waiting on approval">The run is paused until an approver decides.</Alert>
        <Alert tone="danger" title="Run failed" onDismiss={() => undefined}>The node timed out after three attempts.</Alert>
      </Section>

      <Section title="Empty state">
        <EmptyState
          icon={<IconInbox size={28} />}
          title="No queues yet"
          description="Create a queue to hand work items to workflows."
          action={<Button variant="primary"><IconPlus size={16} /> New queue</Button>}
        />
      </Section>

      <Section title="Confirm dialog tones">
        <div className="flex gap-2">
          <Button onClick={() => setDialog('default')}>Open default confirm</Button>
          <Button variant="danger" onClick={() => setDialog('danger')}>Open danger confirm</Button>
        </div>
        {dialog && (
          <ConfirmDialog
            title={dialog === 'danger' ? 'Delete asset' : 'Publish version'}
            confirmLabel={dialog === 'danger' ? 'Delete' : 'Publish'}
            tone={dialog}
            onConfirm={() => setDialog(null)}
            onCancel={() => setDialog(null)}
          >
            {dialog === 'danger' ? 'This removes the asset. Runs already using it are not affected.' : 'This makes the version available to promote.'}
          </ConfirmDialog>
        )}
      </Section>

      <Section title="Application header and footer">
        <div className="overflow-hidden rounded-md border border-line">
          <AppHeaderView info={info} tenant="Acme Corp" user="Jane Operator" onSignOut={() => undefined} />
          <AppFooter info={info} />
        </div>
      </Section>
    </div>
  );
}

/**
 * The style guide page: the same samples in a light and a dark region.
 */
export function StyleGuidePage() {
  return (
    <div className="min-h-screen bg-bg p-4 text-ink">
      <h1 className="mb-1 font-display text-2xl font-semibold">Console style guide</h1>
      <p className="mb-4 text-sm text-ink-soft">
        Dev only. Edit <code className="font-mono">frontend/design-tokens/tokens.css</code> and both columns update.
      </p>
      <div className="grid gap-4 lg:grid-cols-2">
        {(['light', 'dark'] as const).map((theme) => (
          <div key={theme} data-theme={theme} className="rounded-lg border border-line bg-bg p-4 text-ink" aria-label={`${theme} theme`} role="region">
            <h2 className="mb-3 font-display text-xl font-semibold capitalize">{theme} theme</h2>
            <Samples />
          </div>
        ))}
      </div>
    </div>
  );
}
