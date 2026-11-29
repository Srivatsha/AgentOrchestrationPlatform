/**
 * File: guide.ts
 * Added 2026-11-08 (build-user-docs). The user guide's one registry: which Markdown files exist, in
 * which nav group they sit, and what their titles and headings are. The Markdown lives in
 * `src/features/help/content/` and is bundled as raw text (`?raw`), so there is no separate hosting. Adding a
 * page is adding its file and one entry in `PAGE_DEFS` below (see content/updating-the-docs.md).
 * Groups follow the Console nav (`components/navConfig.tsx`), plus "Start here" and "Reference".
 */
import gettingStarted from './content/getting-started.md?raw';
import dashboard from './content/dashboard.md?raw';
import workflowStudio from './content/workflow-studio.md?raw';
import agentHub from './content/agent-hub.md?raw';
import environments from './content/environments.md?raw';
import runs from './content/runs.md?raw';
import approvals from './content/approvals.md?raw';
import queues from './content/queues.md?raw';
import projects from './content/projects.md?raw';
import assets from './content/assets.md?raw';
import personas from './content/personas.md?raw';
import users from './content/users.md?raw';
import models from './content/models.md?raw';
import glossary from './content/glossary.md?raw';
import extending from './content/extending-node-types-and-connectors.md?raw';
import connectorDefs from './content/connectors.md?raw';
import addConnection from './content/add-a-connection.md?raw';
import projectConnections from './content/project-connections.md?raw';
import connections from './content/connections.md?raw';
import browserAutomation from './content/browser-automation.md?raw';
import importConnector from './content/import-connector.md?raw';
import connectorResults from './content/connector-results.md?raw';
import connectDatabase from './content/connect-a-database.md?raw';
import emailIntake from './content/start-a-workflow-from-an-email-inbox.md?raw';
import readDocument from './content/read-a-document.md?raw';
import readTable from './content/read-a-table.md?raw';
import sendEmail from './content/send-an-email.md?raw';
import runTool from './content/run-a-tool-as-a-step.md?raw';
import agentContracts from './content/agent-contracts.md?raw';
import startFromTemplate from './content/start-from-a-template.md?raw';
import tplExtractor from './content/template-document-extractor.md?raw';
import tplValidator from './content/template-validator.md?raw';
import tplClassifier from './content/template-classifier-router.md?raw';
import tplSummarizer from './content/template-summarizer-reporter.md?raw';
import tplDataFetcher from './content/template-data-fetcher.md?raw';
import tplWebNavigator from './content/template-web-navigator.md?raw';
import keyRotation from './content/key-rotation.md?raw';
import updatingTheDocs from './content/updating-the-docs.md?raw';
import { extractHeadings, extractTitle, type GuideHeading } from './slug';

/** One guide page, ready to render and list. */
export interface GuidePage {
  /** URL segment: the page lives at `/help/<slug>`. */
  readonly slug: string;
  /** Page title (from the Markdown's level 1 heading). */
  readonly title: string;
  /** The group heading it is listed under in the table of contents. */
  readonly group: string;
  /** The Markdown source. */
  readonly markdown: string;
  /** Level 2 and 3 headings, for the table of contents and search. */
  readonly headings: readonly GuideHeading[];
}

/** What is written by hand: a slug, its group and its source. Titles and headings are read from the source. */
const PAGE_DEFS: ReadonlyArray<{ slug: string; group: string; markdown: string }> = [
  { slug: 'getting-started', group: 'Start here', markdown: gettingStarted },
  { slug: 'dashboard', group: 'Overview', markdown: dashboard },
  { slug: 'workflow-studio', group: 'Build', markdown: workflowStudio },
  { slug: 'agent-hub', group: 'Build', markdown: agentHub },
  { slug: 'browser-automation', group: 'Build', markdown: browserAutomation },
  { slug: 'import-connector', group: 'Build', markdown: importConnector },
  { slug: 'connector-results', group: 'Build', markdown: connectorResults },
  { slug: 'connect-a-database', group: 'Build', markdown: connectDatabase },
  { slug: 'start-a-workflow-from-an-email-inbox', group: 'Build', markdown: emailIntake },
  { slug: 'read-a-document', group: 'Build', markdown: readDocument },
  { slug: 'read-a-table', group: 'Build', markdown: readTable },
  { slug: 'send-an-email', group: 'Build', markdown: sendEmail },
  { slug: 'run-a-tool-as-a-step', group: 'Build', markdown: runTool },
  { slug: 'agent-contracts', group: 'Build', markdown: agentContracts },
  { slug: 'start-from-a-template', group: 'Build', markdown: startFromTemplate },
  { slug: 'template-document-extractor', group: 'Build', markdown: tplExtractor },
  { slug: 'template-validator', group: 'Build', markdown: tplValidator },
  { slug: 'template-classifier-router', group: 'Build', markdown: tplClassifier },
  { slug: 'template-summarizer-reporter', group: 'Build', markdown: tplSummarizer },
  { slug: 'template-data-fetcher', group: 'Build', markdown: tplDataFetcher },
  { slug: 'template-web-navigator', group: 'Build', markdown: tplWebNavigator },
  { slug: 'environments', group: 'Release', markdown: environments },
  { slug: 'runs', group: 'Execution', markdown: runs },
  { slug: 'approvals', group: 'Execution', markdown: approvals },
  { slug: 'queues', group: 'Execution', markdown: queues },
  { slug: 'projects', group: 'Configure', markdown: projects },
  { slug: 'assets', group: 'Configure', markdown: assets },
  // Connections moved from Build to Configure (build-setup-getting-started, owner decision 2026-11-25).
  { slug: 'connections', group: 'Configure', markdown: connections },
  { slug: 'add-a-connection', group: 'Configure', markdown: addConnection },
  { slug: 'project-connections', group: 'Configure', markdown: projectConnections },
  { slug: 'connectors', group: 'Configure', markdown: connectorDefs },
  { slug: 'users', group: 'Configure', markdown: users },
  { slug: 'personas', group: 'Configure', markdown: personas },
  { slug: 'models', group: 'Configure', markdown: models },
  { slug: 'key-rotation', group: 'Configure', markdown: keyRotation },
  { slug: 'glossary', group: 'Reference', markdown: glossary },
  { slug: 'extending-node-types-and-connectors', group: 'Reference', markdown: extending },
  { slug: 'updating-the-docs', group: 'Reference', markdown: updatingTheDocs },
];

/** Every guide page, in table-of-contents order. */
export const GUIDE_PAGES: readonly GuidePage[] = PAGE_DEFS.map((def) => ({
  ...def,
  title: extractTitle(def.markdown) || def.slug,
  headings: extractHeadings(def.markdown),
}));

/** The page shown at `/help` with no slug. */
export const DEFAULT_GUIDE_SLUG = 'getting-started';

/**
 * Finds a page by slug.
 * @param slug The URL segment; undefined means the default page.
 * @returns The page, or undefined when there is none.
 */
export function findGuidePage(slug: string | undefined): GuidePage | undefined {
  return GUIDE_PAGES.find((p) => p.slug === (slug ?? DEFAULT_GUIDE_SLUG));
}

/**
 * Lists the table of contents: pages grouped in first-seen order.
 * @returns Each group's label with its pages.
 */
export function guideGroups(): ReadonlyArray<{ label: string; pages: readonly GuidePage[] }> {
  const groups: Array<{ label: string; pages: GuidePage[] }> = [];
  for (const page of GUIDE_PAGES) {
    let group = groups.find((g) => g.label === page.group);
    if (!group) {
      group = { label: page.group, pages: [] };
      groups.push(group);
    }
    group.pages.push(page);
  }
  return groups;
}

/**
 * The route for a guide page or one of its sections.
 * @param slug The page slug.
 * @param sectionId Optional heading anchor, for a deep link such as `/help/runs#cancel`.
 * @returns The path.
 */
export function helpPath(slug: string, sectionId?: string): string {
  return sectionId ? `/help/${slug}#${sectionId}` : `/help/${slug}`;
}

/** One search hit: a page, or a heading inside one. */
export interface GuideSearchHit {
  /** Page it belongs to. */
  readonly page: GuidePage;
  /** The matched heading, or null when the page title matched. */
  readonly heading: GuideHeading | null;
  /** Route to open. */
  readonly to: string;
}

/**
 * Searches page titles and headings (not body text).
 * @param query What the reader typed.
 * @returns Matches in page order; empty for a blank query.
 * @remarks
 * Steps:
 * 1. Blank query: no hits.
 * 2. Split the query into lower-case words; a title or heading matches when it contains every word.
 * 3. For each page, add a hit for the title, then one for each matching heading.
 */
export function searchGuide(query: string): GuideSearchHit[] {
  const words = query.toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length === 0) return [];
  const matches = (text: string) => words.every((w) => text.toLowerCase().includes(w));
  const hits: GuideSearchHit[] = [];
  for (const page of GUIDE_PAGES) {
    if (matches(page.title)) hits.push({ page, heading: null, to: helpPath(page.slug) });
    for (const heading of page.headings) {
      if (matches(heading.text)) hits.push({ page, heading, to: helpPath(page.slug, heading.id) });
    }
  }
  return hits;
}
