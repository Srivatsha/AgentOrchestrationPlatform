/**
 * File: permissionGroups.ts
 * Pure helpers for the Personas page's "Personas and permissions" grid. A permission code's area is the text before its first
 * dot (`workflows.author` is in `workflows`), shown under a friendly group name. Known prefixes map to a name (singular spellings
 * too); an unknown prefix is shown capitalised, so a new permission area never breaks or hides. Also derives a readable label
 * ("Publish agents") from a code and the Level (Tenant or Project) of a permission. Level follows today's rules: project-scoped
 * areas are runs, queues, assets, project membership and LLM keys/settings; everything else is Tenant.
 * The area names cover every prefix in the seeded permission codes (src/DataModel Scripts) and the Console's own spellings.
 */

/** Friendly group names for the code prefixes the platform uses today. */
const AREA_NAMES: Readonly<Record<string, string>> = {
  agent: 'Agents',
  agents: 'Agents',
  tool: 'Tools',
  tools: 'Tools',
  workflow: 'Workflows',
  workflows: 'Workflows',
  run: 'Runs',
  runs: 'Runs',
  approval: 'Approvals',
  approvals: 'Approvals',
  artifact: 'Artifacts',
  artifacts: 'Artifacts',
  asset: 'Assets',
  assets: 'Assets',
  audit: 'Audit',
  connector: 'Connectors',
  connectors: 'Connectors',
  credentials: 'Credentials',
  intake: 'Intake',
  llm: 'AI models',
  project: 'Projects',
  projects: 'Projects',
  queue: 'Queues',
  queues: 'Queues',
  usage: 'Usage',
  studio: 'Studio',
  trigger: 'Triggers',
  version: 'Versions',
  svc: 'Service accounts',
  persona: 'Admin',
  personas: 'Admin',
  user: 'Admin',
  users: 'Admin',
  admin: 'Admin',
};

/** The noun a label uses for each prefix ("Publish agents"). */
const NOUNS: Readonly<Record<string, string>> = {
  agent: 'agents',
  agents: 'agents',
  tool: 'tools',
  tools: 'tools',
  workflow: 'workflows',
  workflows: 'workflows',
  run: 'runs',
  runs: 'runs',
  approval: 'approvals',
  approvals: 'approvals',
  artifact: 'artifacts',
  artifacts: 'artifacts',
  asset: 'assets',
  assets: 'assets',
  audit: 'the audit log',
  connector: 'connectors',
  connectors: 'connectors',
  credentials: 'credentials',
  intake: 'intake',
  project: 'projects',
  projects: 'projects',
  queue: 'queues',
  queues: 'queues',
  usage: 'usage',
  persona: 'personas',
  personas: 'personas',
  user: 'users',
  users: 'users',
};

/** Display verbs for the last segment of a code. */
const VERBS: Readonly<Record<string, string>> = {
  view: 'View',
  read: 'Read',
  manage: 'Manage',
  publish: 'Publish',
  author: 'Author',
  promote: 'Promote',
  cancel: 'Cancel',
  start: 'Start',
  resolve: 'Resolve',
  download: 'Download',
  archive: 'Archive',
  create: 'Create',
  edit: 'Edit',
  delete: 'Delete',
  assign: 'Assign',
  revoke: 'Revoke',
  rerun: 'Re-run',
  restore: 'Restore',
};

/** Whole-code labels for the irregular codes (more than two segments, or a noun that does not fit the pattern). */
const LABEL_OVERRIDES: Readonly<Record<string, string>> = {
  'credentials.hosts.manage': 'Manage credential hosts',
  'llm.settings.manage': 'Manage AI model settings',
  'llm.keys.manage': 'Manage AI provider keys',
  'llm.manage': 'Manage AI models',
  'project.members.manage': 'Manage project members',
  'usage.view': 'View AI usage',
  'audit.read': 'Read the audit log',
  'studio.chat': 'Use Studio chat',
  'trigger.manage': 'Manage triggers',
  'version.restore': 'Restore versions',
  'svc.credentials.lease': 'Lease credentials (service)',
  'svc.credentials.probe': 'Probe credentials (service)',
  'svc.credentials.revoke': 'Revoke credentials (service)',
};

/** The level at which a permission applies. */
export type PermissionLevel = 'Tenant' | 'Project';

/** One group of permission codes under a shared heading. */
export interface PermissionGroup {
  /** The heading shown for the group. */
  readonly title: string;
  /** The group's codes, sorted. */
  readonly codes: readonly string[];
}

/**
 * Names the area of a permission code.
 * @param code A permission code such as `workflows.author`.
 * @returns The friendly group name, or the capitalised prefix when it is not a known one.
 */
export function areaTitle(code: string): string {
  const prefix = code.split('.')[0] ?? code;
  return AREA_NAMES[prefix.toLowerCase()] ?? prefix.charAt(0).toUpperCase() + prefix.slice(1);
}

/**
 * The part of a code under its group heading.
 * @param code A permission code.
 * @returns The text after the first dot (`manage`, `hosts.manage`), or the whole code when it has no dot.
 */
export function codeLabel(code: string): string {
  const i = code.indexOf('.');
  return i < 0 ? code : code.slice(i + 1);
}

/**
 * A readable label for a code.
 * @param code A permission code such as `agents.publish`.
 * @returns "Publish agents".
 * @remarks Steps: use the whole-code override when there is one; else verb + noun for a two-segment code with a known verb and noun;
 * else a humanised code ("Newarea thing").
 */
export function permissionLabel(code: string): string {
  const override = LABEL_OVERRIDES[code.toLowerCase()];
  if (override) return override;
  const parts = code.toLowerCase().split('.');
  const verb = VERBS[parts[parts.length - 1] ?? ''];
  const noun = NOUNS[parts[0] ?? ''];
  if (parts.length === 2 && verb && noun) return `${verb} ${noun}`;
  const human = parts.join(' ');
  return human.charAt(0).toUpperCase() + human.slice(1);
}

/**
 * The level of a permission.
 * @param code A permission code.
 * @returns `Project` for runs, queues, assets, project membership and LLM keys/settings; `Tenant` for everything else.
 */
export function permissionLevel(code: string): PermissionLevel {
  const c = code.toLowerCase();
  const prefix = c.split('.')[0] ?? c;
  if (['run', 'runs', 'queue', 'queues', 'asset', 'assets'].includes(prefix)) return 'Project';
  if (c.startsWith('project.members') || c.startsWith('projects.members')) return 'Project';
  if (c.startsWith('llm.keys') || c.startsWith('llm.settings')) return 'Project';
  return 'Tenant';
}

/**
 * Groups permission codes by area.
 * @param codes Every code to show (duplicates are ignored).
 * @returns Groups ordered by title, each with its codes sorted; codes of different prefixes that share a title (users and personas under Admin) sit together.
 * @remarks Steps: de-duplicate, bucket by {@link areaTitle}, sort buckets by title and codes alphabetically.
 */
export function groupPermissions(codes: readonly string[]): PermissionGroup[] {
  const buckets = new Map<string, string[]>();
  for (const code of new Set(codes)) {
    const title = areaTitle(code);
    buckets.set(title, [...(buckets.get(title) ?? []), code]);
  }
  return [...buckets.entries()]
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([title, list]) => ({ title, codes: [...list].sort() }));
}
