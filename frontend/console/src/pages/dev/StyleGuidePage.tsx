/**
 * File: StyleGuidePage.tsx
 * The dev-only style guide at `/dev/ui` (registered in `router.tsx` only when
 * `import.meta.env.DEV`, so it is not part of a production build). It shows every shared token and
 * component twice, once in a forced-light region and once in a forced-dark region, side by side,
 * using the scoped `[data-theme]` selectors in `tokens.css`. To prove the one-file rule, edit one
 * token (for example `--color-accent`) and watch buttons, tabs, the header mark and the focus ring
 * change together with no other edit. It needs no session, API or database.
 * Updated 2026-11-11 (build-console-brand): the colour tokens include the accent text, code background and header band tokens, the header section shows the Swyft band in each theme (single-tenant, multi-tenant menu and production), and syntax contrast is measured on the code background.
 * Updated (build-code-viewer): a Syntax tokens section measures each syntax colour's live contrast in each theme, and a Code viewer section shows JsonView and CodeBlock in every language.
 */
import { useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { AppFooter } from '../../components/chrome/AppFooter';
import { AppHeaderView } from '../../components/chrome/AppHeader';
import { readAppInfo } from '../../components/chrome/appInfo';
import { IconInbox, IconPlus, IconTrash } from '../../components/icons';
import { Alert } from '../../components/ui/Alert';
import { Button } from '../../components/ui/Button';
import { CodeBlock } from '../../components/ui/CodeBlock';
import { contrastRatio, parseRgb } from '../../components/ui/code/contrastRatio';
import { TOKEN_CLASS, type TokenKind } from '../../components/ui/code/tokens';
import { JsonView } from '../../components/ui/JsonView';
import { ReadOnlyGraphView } from '../../release/components/ReadOnlyGraphView';
import type { WorkflowGraph } from '../../studio/domain/types';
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
  { name: 'accent-text', swatch: 'bg-accent-text' },
  { name: 'accent-wash', swatch: 'bg-accent-wash' },
  { name: 'code-bg', swatch: 'bg-code-bg' },
  { name: 'success', swatch: 'bg-success' },
  { name: 'success-tint', swatch: 'bg-success-tint' },
  { name: 'warning', swatch: 'bg-warning' },
  { name: 'warning-tint', swatch: 'bg-warning-tint' },
  { name: 'danger', swatch: 'bg-danger' },
  { name: 'danger-tint', swatch: 'bg-danger-tint' },
  { name: 'header-bg', swatch: 'bg-header-bg' },
  { name: 'header-rule', swatch: 'bg-header-rule' },
  { name: 'header-hover', swatch: 'bg-header-hover' },
  { name: 'header-active', swatch: 'bg-header-active' },
  { name: 'header-mark', swatch: 'bg-header-mark' },
  { name: 'header-badge-bg', swatch: 'bg-header-badge-bg' },
];

/** Sample payload for the code viewer: every JSON token type, nesting to fold, and a long string. */
const SAMPLE_JSON = '{"claimId":"C-48213","amount":1249.5,"approved":true,"reviewer":null,"lines":[{"sku":"A-1","qty":2},{"sku":"B-7","qty":1}],"note":"Shown exactly as the Gateway returned it"}';

/** Short snippets in each on-demand language, written as template literals so the line breaks are real. */
const CODE_SAMPLES = {
  expression: `# totals
total = {{nodes.fetch.output.amount}} * 2
label = "Claim " + {{input.claimId}}`,
  sql: `SELECT id, amount -- open claims
FROM claims
WHERE status = 'Open' AND amount > 100;`,
  javascript: `const total = items.reduce((n, i) => n + i.qty, 0);
return { total, ok: true, note: null }; // done`,
  csharp: `public record Claim(string Id, decimal Amount)
{
    public bool IsLarge => Amount > 1000m; // review
}`,
};

/** A small graph for the Live config Structure view sample: one node of several types, a link, an expression and JSON. */
const SAMPLE_GRAPH: WorkflowGraph = {
  startNodeId: 'fetch',
  nodes: [
    { nodeId: 'fetch', nodeType: 'toolkit.http', displayName: 'Fetch claim', properties: { Url: 'https://example.test/claims/48213', Method: 'GET', Timeout: '30' } },
    { nodeId: 'shape', nodeType: 'transform.set', properties: { Fields: CODE_SAMPLES.expression, Mode: 'replace' } },
    { nodeId: 'review', nodeType: 'approval.human', properties: { AssigneeRule: 'role:Approver', SlaWindowMinutes: '120', Context: '{"queue":"claims","priority":2}' } },
    { nodeId: 'done', nodeType: 'terminal', properties: {} },
  ],
  edges: [
    { edgeId: 'e1', fromNodeId: 'fetch', toNodeId: 'shape', conditionType: 'OnSuccess' },
    { edgeId: 'e2', fromNodeId: 'shape', toNodeId: 'review', conditionType: 'Always' },
    { edgeId: 'e3', fromNodeId: 'review', toNodeId: 'done', conditionType: 'OnSuccess' },
  ],
};

/** The syntax token kinds measured on the style guide, in display order. */
const SYNTAX_KINDS: readonly TokenKind[] = ['key', 'string', 'number', 'boolean', 'null', 'punct', 'keyword', 'comment'];

/**
 * One syntax token's live contrast on the code background of the region it is rendered in.
 * @param props The token kind.
 * @remarks
 * Steps: after layout, read the sample's computed text colour and its code box's computed background
 * from the browser, compute the WCAG ratio, and show it with a pass or fail against AA (4.5:1).
 */
function SyntaxSwatch({ kind }: { kind: TokenKind }) {
  const ref = useRef<HTMLLIElement>(null);
  const [ratio, setRatio] = useState<number | null>(null);
  useLayoutEffect(() => {
    const el = ref.current;
    const sample = el?.querySelector('[data-sample]');
    if (!el || !sample) return;
    const fg = parseRgb(getComputedStyle(sample).color);
    const bg = parseRgb(getComputedStyle(el).backgroundColor);
    if (fg && bg) setRatio(contrastRatio(fg, bg));
  }, []);
  return (
    <li ref={ref} className="flex items-center justify-between gap-2 rounded-sm bg-code-bg px-2 py-1 font-mono text-xs">
      <span data-sample className={TOKEN_CLASS[kind]}>
        {kind}
      </span>
      <span className="text-ink-soft" data-testid={`contrast-${kind}`}>
        {ratio === null ? '...' : `${ratio.toFixed(2)}:1 ${ratio >= 4.5 ? 'AA pass' : 'AA FAIL'}`}
      </span>
    </li>
  );
}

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

      <Section title="Syntax tokens (live contrast on code-bg)">
        <ul className="grid grid-cols-2 gap-2">
          {SYNTAX_KINDS.map((k) => (
            <SyntaxSwatch key={k} kind={k} />
          ))}
        </ul>
      </Section>

      <Section title="Code viewer: JsonView and CodeBlock">
        <JsonView value={SAMPLE_JSON} label="Sample payload" maxHeightClass="max-h-72" />
        <JsonView value={'{"truncated": "this was cut off'} label="Invalid JSON sample" />
        <CodeBlock code={CODE_SAMPLES.expression} language="expression" label="Expression sample" lineNumbers={false} />
        <CodeBlock code={CODE_SAMPLES.sql} language="sql" label="SQL sample" />
        <CodeBlock code={CODE_SAMPLES.javascript} language="javascript" label="JavaScript sample" />
        <CodeBlock code={CODE_SAMPLES.csharp} language="csharp" label="C# sample" />
      </Section>

      <Section title="Live config Structure view">
        <ReadOnlyGraphView graph={SAMPLE_GRAPH} />
      </Section>

      <Section title="Application header and footer">
        <div className="overflow-hidden rounded-md border border-line">
          <AppHeaderView info={info} tenant="Acme Corp" user="Jane Operator" onSignOut={() => undefined} />
          <AppHeaderView
            info={{ ...info, environment: 'Production', isProduction: true }}
            tenant="Acme Corp"
            user="Jane Operator"
            onSignOut={() => undefined}
            memberships={[
              { tenantId: 't1', tenantName: 'Acme Corp', personas: ['Admin'], isCurrent: true },
              { tenantId: 't2', tenantName: 'Globex', personas: ['Viewer'], isCurrent: false },
            ]}
          />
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
