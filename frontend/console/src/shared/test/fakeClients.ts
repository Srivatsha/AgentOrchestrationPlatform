/**
 * File: fakeClients.ts
 * Hand-written fakes implementing `IWorkflowRunReadClient`/`IApprovalClient` and (build-console-module-tests) the Project/Queue/Asset/Persona/Dashboard clients directly, for
 * component tests to inject via `ClientProvider`'s `clients` prop. Per this chunk's Definition
 * of Done, component tests mock these interfaces -- never the network layer (no MSW, no fetch
 * mocking) -- so these fakes are the one and only test double component tests should need.
 *
 * Fields are assigned explicitly in the constructor body rather than via parameter-property
 * shorthand, because this project's `erasableSyntaxOnly` TS setting (which guarantees every
 * TypeScript-only construct erases to nothing at compile time) forbids that shorthand.
 */
import type { IApprovalClient } from '@/shared/api/IApprovalClient';
import type { IProjectClient, ProjectMember, ProjectSummary } from '@/shared/api/IProjectClient';
import type { IQueueClient, QueueExportResult, QueueItemDetail, QueueItemFilter, QueueItemStatus, QueueItemsPage, WorkQueueSummary } from '@/shared/api/IQueueClient';
import type { AssetSummary, AssetTypeName, IAssetClient } from '@/shared/api/IAssetClient';
import type { IPersonaClient, Persona } from '@/shared/api/IPersonaClient';
import type { AdminUser, DirectoryMember, IAdminUsersClient, PersonaHolders } from '@/shared/api/IAdminUsersClient';
import type { DashboardDaily, DashboardSummary, IDashboardClient, ProjectMetricsSummary } from '@/shared/api/IDashboardClient';
import type { IWorkflowRunReadClient } from '@/shared/api/IWorkflowRunReadClient';
import type { ApprovalCounts, ApprovalListFilter, ApprovalSummary, ApprovalDecision, ApprovalTask, ApprovalTaskDetail, RunDetail, RunSummaryPage, Paged } from '@/shared/api/types';

/** A configurable fake `IWorkflowRunReadClient` for tests. */
export class FakeWorkflowRunReadClient implements IWorkflowRunReadClient {
  private readonly page: RunSummaryPage;
  private readonly detail: RunDetail | null;

  /**
   * @param page The page `listRuns` always returns, regardless of the `cursor`/`pageSize` a
   * caller passes -- defaults to an empty page so a test that only needs `getRunDetail` doesn't
   * have to construct one.
   * @param detail The single run `getRunDetail` returns for any `runId`, or `null` to make every
   * `getRunDetail` call reject (simulating "no such run configured for this test").
   */
  constructor(page: RunSummaryPage = { items: [], nextCursor: null }, detail: RunDetail | null = null) {
    this.page = page;
    this.detail = detail;
  }

  /** @returns The fixed `page` passed to the constructor, ignoring cursor/pageSize. */
  async listRuns(): Promise<RunSummaryPage> {
    return this.page;
  }

  /**
   * @param runId Used only in the thrown error's message when no `detail` was configured; never
   * used to select between multiple runs (this fake only ever knows about one).
   * @returns The fixed `detail` passed to the constructor.
   * @throws {Error} If the constructor was given `null`, so a test that forgot to configure a
   * detail fails loudly instead of silently rendering an empty page.
   */
  async getRunDetail(runId: string): Promise<RunDetail> {
    if (!this.detail) {
      throw new Error(`No fake detail configured for ${runId}`);
    }
    return this.detail;
  }
}

/** Optional scripted behaviour for `FakeApprovalClient`: closed tasks, per-task details, and failures. */
export interface FakeApprovalOptions {
  resolved?: ApprovalTask[];
  /** The summary's projectId argument is recorded in `summaryCalls`; this scripts a 404 for it (an unreachable project). */
  summaryError?: Error;
  /** The team-scope pending list (`scope=team`); defaults to the pending tasks. */
  team?: ApprovalTask[];
  details?: Record<string, ApprovalTaskDetail>;
  pendingError?: Error;
  resolvedError?: Error;
  detailError?: Error;
  /** The links count `getCounts` reports (default 0); inbox and team come from the pending and team lists. */
  links?: number;
}

/** A configurable fake `IApprovalClient` for tests, recording every `resolve` call it receives
 * and letting a test script a canned response sequence (used to simulate the 409 race). */
export class FakeApprovalClient implements IApprovalClient {
  public readonly resolveCalls: { taskId: string; decision: ApprovalDecision; comment?: string }[] = [];
  private readonly tasks: ApprovalTask[];
  private readonly resolveBehavior: (taskId: string, callIndex: number) => void | Promise<never>;
  private readonly options: FakeApprovalOptions;

  /**
   * @param tasks The fixed list `listPendingTasks` always returns -- defaults to empty so a test
   * that only exercises `resolve` doesn't have to construct task fixtures.
   * @param resolveBehavior Scripted per-call side effect invoked from inside `resolve`, keyed by
   * `callIndex` (0 for the first call to this instance, 1 for the second, and so on). Return
   * normally to simulate success, or `throw` (e.g. an `ApiError` with status 409) to simulate a
   * failure on that specific call -- this is how a test scripts "first resolve succeeds, second
   * resolve racing it gets a 409" without any real network involved. Defaults to a no-op (every
   * call succeeds).
   */
  constructor(
    tasks: ApprovalTask[] = [],
    resolveBehavior: (taskId: string, callIndex: number) => void | Promise<never> = () => {},
    options: FakeApprovalOptions = {},
  ) {
    this.tasks = tasks;
    this.resolveBehavior = resolveBehavior;
    this.options = options;
  }

  /** @returns The fixed `tasks` passed to the constructor, or throws `options.pendingError` when set. */
  async listPendingTasks(): Promise<ApprovalTask[]> {
    if (this.options.pendingError) throw this.options.pendingError;
    return this.tasks;
  }

  /** @returns `options.resolved` (default empty), or throws `options.resolvedError` when set. */
  async listResolvedTasks(): Promise<ApprovalTask[]> {
    if (this.options.resolvedError) throw this.options.resolvedError;
    return this.options.resolved ?? [];
  }

  /** Every page the grids asked for, in call order: which list, the page and the page size. */
  public readonly pageCalls: { list: 'pending' | 'resolved' | 'team'; page: number; pageSize: number }[] = [];

  /** @returns One slice of the pending `tasks` (page and size as asked) and the full count; throws `options.pendingError` when set. */
  async listPendingTasksPage(page: number, pageSize: number, scope: 'mine' | 'team' = 'mine', filter?: ApprovalListFilter): Promise<Paged<ApprovalTask>> {
    this.pageCalls.push({ list: scope === 'team' ? 'team' : 'pending', page, pageSize });
    this.filterCalls.push({ list: scope === 'team' ? 'team' : 'pending', filter });
    if (filter?.sla) {
      const now = Date.now();
      const all = this.tasks.filter((t) => (filter.sla === 'overdue' ? t.slaDueAt.getTime() < now : t.slaDueAt.getTime() >= now && t.slaDueAt.getTime() < now + 24 * 3_600_000));
      return { items: all.slice((page - 1) * pageSize, page * pageSize), totalCount: all.length };
    }
    if (this.options.pendingError) throw this.options.pendingError;
    if (scope === 'team') {
      const team = this.options.team ?? this.tasks;
      return { items: team.slice((page - 1) * pageSize, page * pageSize), totalCount: team.length };
    }
    return { items: this.tasks.slice((page - 1) * pageSize, page * pageSize), totalCount: this.tasks.length };
  }

  /** Every `getCounts` call so far (the page and the nav poll it). */
  public countCalls = 0;

  /** Every `getSummary` call: the project asked for (null = all) and the window start. */
  public readonly summaryCalls: { projectId: string | null; since: Date }[] = [];

  /** Every list filter passed to the paged list calls, in call order (undefined when none). */
  public readonly filterCalls: { list: 'pending' | 'team' | 'resolved'; filter: ApprovalListFilter | undefined }[] = [];

  /** @returns A summary computed from the fake's own lists: overdue and due-soon from the pending tasks' SLA, completed from `options.resolved` decided since the window; throws `options.summaryError` when set. */
  async getSummary(projectId: string | null, since: Date): Promise<ApprovalSummary> {
    this.summaryCalls.push({ projectId, since });
    if (this.options.summaryError) throw this.options.summaryError;
    const now = Date.now();
    const pending = this.tasks.filter((t) => t.status === 'Pending');
    const team = (this.options.team ?? this.tasks).filter((t) => t.status === 'Pending');
    const overdue = pending.filter((t) => t.slaDueAt.getTime() < now).length;
    const dueSoon = pending.filter((t) => t.slaDueAt.getTime() >= now && t.slaDueAt.getTime() < now + 24 * 3_600_000).length;
    const done = (this.options.resolved ?? []).filter((t) => t.status === 'Resolved' && t.resolvedAt && t.resolvedAt.getTime() >= since.getTime());
    const avg = done.length === 0 ? null : done.reduce((sum, t) => sum + (t.resolvedAt!.getTime() - t.createdAt.getTime()) / 1000, 0) / done.length;
    const links = this.options.links ?? 0;
    return { inbox: pending.length, team: team.length, links, total: pending.length + links, overdue, dueSoon, completedCount: done.length, averageDecisionSeconds: avg };
  }

  /** @returns Counts computed from the fake's own lists: inbox is the pending tasks, team the team list, links `options.links`; throws `options.pendingError` when set. */
  async getCounts(): Promise<ApprovalCounts> {
    this.countCalls += 1;
    if (this.options.pendingError) throw this.options.pendingError;
    const inbox = this.tasks.filter((t) => t.status === 'Pending').length;
    const team = (this.options.team ?? this.tasks).filter((t) => t.status === 'Pending').length;
    const links = this.options.links ?? 0;
    return { inbox, team, links, total: inbox + links };
  }

  /** @returns One slice of `options.resolved` (page and size as asked) and the full count; throws `options.resolvedError` when set. */
  async listResolvedTasksPage(page: number, pageSize: number, filter?: ApprovalListFilter): Promise<Paged<ApprovalTask>> {
    this.pageCalls.push({ list: 'resolved', page, pageSize });
    this.filterCalls.push({ list: 'resolved', filter });
    if (this.options.resolvedError) throw this.options.resolvedError;
    const since = filter?.since ? new Date(filter.since).getTime() : null;
    const all = (this.options.resolved ?? []).filter((t) => since === null || (t.status === 'Resolved' && t.resolvedAt !== null && t.resolvedAt.getTime() >= since));
    return { items: all.slice((page - 1) * pageSize, page * pageSize), totalCount: all.length };
  }

  /**
   * @param taskId The task to read.
   * @returns The configured detail for that id, or a detail built around the pending task with that id.
   * @throws `options.detailError` when set; an Error when the id is unknown.
   */
  async getTask(taskId: string): Promise<ApprovalTaskDetail> {
    if (this.options.detailError) throw this.options.detailError;
    const configured = this.options.details?.[taskId];
    if (configured) return configured;
    const task = this.tasks.find((t) => t.taskId === taskId);
    if (!task) throw new Error(`No fake task ${taskId}`);
    return { task, runInputJson: null, precedingOutputJson: null, truncated: false };
  }

  /**
   * Records every call it receives in `resolveCalls` (in call order, including `comment`), then
   * runs the scripted `resolveBehavior` for that call's index -- so a test can both assert on
   * exactly which calls actually went out and control whether each one succeeds or throws.
   * @param taskId The task being resolved; recorded as-is and passed through to `resolveBehavior`.
   * @param decision The decision being recorded; not otherwise validated by this fake.
   * @param comment Optional comment; recorded as-is.
   */
  async resolve(taskId: string, decision: ApprovalDecision, comment?: string): Promise<void> {
    const callIndex = this.resolveCalls.length;
    this.resolveCalls.push({ taskId, decision, comment });
    await this.resolveBehavior(taskId, callIndex);
  }
}

/** One recorded call on a fake: the method name and its arguments, in call order. */
export interface FakeCall {
  method: string;
  args: unknown[];
}

/**
 * Shared base for the module fakes: records every call, and lets a test script a failure per
 * method (`failOn`) so a server 403/409/400 can be simulated without touching the network.
 */
abstract class RecordingFake {
  /** Every call received, in order. */
  readonly calls: FakeCall[] = [];
  /** Errors to throw, keyed by method name. */
  readonly failOn: Record<string, Error> = {};

  /**
   * Records the call and throws the scripted error for it, if any.
   * @param method The interface method being called.
   * @param args Its arguments, kept for assertions.
   */
  protected record(method: string, args: unknown[]): void {
    this.calls.push({ method, args });
    const err = this.failOn[method];
    if (err) throw err;
  }

  /**
   * @param method The method to look for.
   * @returns The arguments of every call to that method.
   */
  argsOf(method: string): unknown[][] {
    return this.calls.filter((c) => c.method === method).map((c) => c.args);
  }
}

/** A configurable fake `IProjectClient`: serves fixed projects and members, records writes. */
export class FakeProjectClient extends RecordingFake implements IProjectClient {
  projects: ProjectSummary[];
  archived: ProjectSummary[] = [];
  members: ProjectMember[];

  /**
   * @param projects The projects `listProjects` returns.
   * @param members The members `listMembers` returns for any project.
   */
  constructor(projects: ProjectSummary[] = [], members: ProjectMember[] = []) {
    super();
    this.projects = projects;
    this.members = members;
  }

  /** @returns The configured projects. */
  async listProjects(): Promise<ProjectSummary[]> {
    this.record('listProjects', []);
    return this.projects;
  }

  /** @returns The configured archived projects. */
  async listArchivedProjects(): Promise<ProjectSummary[]> {
    this.record('listArchivedProjects', []);
    return this.archived;
  }

  /** Records the restore (or throws the scripted error). */
  async restoreProject(projectId: string): Promise<void> {
    this.record('restoreProject', [projectId]);
  }

  /** Records the create and returns a fixed id. */
  async createProject(name: string, description: string | null): Promise<{ projectId: string }> {
    this.record('createProject', [name, description]);
    return { projectId: 'new-project' };
  }

  /** Records the archive. */
  async archiveProject(projectId: string): Promise<void> {
    this.record('archiveProject', [projectId]);
  }

  /** Records the update. */
  async updateProject(projectId: string, name: string, description: string | null): Promise<void> {
    this.record('updateProject', [projectId, name, description]);
  }

  /** @returns The configured members. */
  async listMembers(projectId: string): Promise<ProjectMember[]> {
    this.record('listMembers', [projectId]);
    return this.members;
  }

  /** Records the page request and returns one slice of the configured members with the full count. */
  async listMembersPage(projectId: string, page: number, pageSize: number): Promise<Paged<ProjectMember>> {
    this.record('listMembersPage', [projectId, page, pageSize]);
    return { items: this.members.slice((page - 1) * pageSize, page * pageSize), totalCount: this.members.length };
  }

  /** Records the member add. */
  async addMember(projectId: string, userId: string, personaRoleId: string): Promise<void> {
    this.record('addMember', [projectId, userId, personaRoleId]);
  }

  /** Records the member removal. */
  async removeMember(projectId: string, userId: string): Promise<void> {
    this.record('removeMember', [projectId, userId]);
  }
}

/** A configurable fake `IQueueClient`: serves fixed queues and one items page, records writes. */
export class FakeQueueClient extends RecordingFake implements IQueueClient {
  queues: WorkQueueSummary[];
  itemsPage: QueueItemsPage;

  /**
   * @param queues The queues `listQueues` returns.
   * @param itemsPage The page `listItems` returns.
   */
  constructor(queues: WorkQueueSummary[] = [], itemsPage: QueueItemsPage = { items: [], totalCount: 0, page: 1, pageSize: 25 }) {
    super();
    this.queues = queues;
    this.itemsPage = itemsPage;
  }

  /** @returns The configured queues. */
  async listQueues(projectId?: string | null): Promise<WorkQueueSummary[]> {
    this.record('listQueues', [projectId]);
    return this.queues;
  }

  /** Records the create and returns a fixed id. */
  async createQueue(name: string, maxRetries: number, projectId: string | null): Promise<{ queueId: string }> {
    this.record('createQueue', [name, maxRetries, projectId]);
    return { queueId: 'new-queue' };
  }

  /** @returns The configured items page. */
  async listItems(queueId: string, page: number, pageSize: number, status?: QueueItemStatus | null, filter?: QueueItemFilter): Promise<QueueItemsPage> {
    this.record('listItems', filter ? [queueId, page, pageSize, status, filter] : [queueId, page, pageSize, status]);
    return this.itemsPage;
  }

  /** The detail `getItem` returns; when null, `getItem` builds one from the first item of the page. */
  detail: QueueItemDetail | null = null;
  /** What `exportItems` returns, or an error to throw. */
  exportResult: QueueExportResult | Error = { blob: new Blob(['a']), truncated: false };

  /** @returns The configured detail. */
  async getItem(queueId: string, itemId: string): Promise<QueueItemDetail> {
    this.record('getItem', [queueId, itemId]);
    return this.detail ?? { item: this.itemsPage.items.find((i) => i.itemId === itemId) ?? this.itemsPage.items[0], attempts: null, content: null };
  }

  /** Records the export and returns (or throws) the configured result. */
  async exportItems(queueId: string, status?: QueueItemStatus | null, filter?: QueueItemFilter): Promise<QueueExportResult> {
    this.record('exportItems', [queueId, status ?? null, filter ?? {}]);
    if (this.exportResult instanceof Error) throw this.exportResult;
    return this.exportResult;
  }

  /** Records the re-queue. */
  async requeueItem(queueId: string, itemId: string): Promise<void> {
    this.record('requeueItem', [queueId, itemId]);
  }

  /** Records the add and returns a fixed id. */
  async addItem(queueId: string, specificContentJson: string, reference: string | null, priority: number): Promise<{ itemId: string }> {
    this.record('addItem', [queueId, specificContentJson, reference, priority]);
    return { itemId: 'new-item' };
  }
}

/** A configurable fake `IAssetClient`: serves fixed asset rows, records writes. */
export class FakeAssetClient extends RecordingFake implements IAssetClient {
  assets: AssetSummary[];

  /** @param assets The rows `listAssets` returns. */
  constructor(assets: AssetSummary[] = []) {
    super();
    this.assets = assets;
  }

  /** @returns The configured rows. */
  async listAssets(projectId?: string | null): Promise<AssetSummary[]> {
    this.record('listAssets', [projectId]);
    return this.assets;
  }

  /** Records the page request and returns one slice of the rows (the Shared view keeps project-less rows only) with the count after that filter. */
  async listAssetsPage(projectId: string | null | undefined, sharedOnly: boolean, page: number, pageSize: number): Promise<Paged<AssetSummary>> {
    this.record('listAssetsPage', [projectId, sharedOnly, page, pageSize]);
    const rows = this.assets.filter((a) => (projectId ? a.projectId === projectId : sharedOnly ? a.projectId === null : true));
    return { items: rows.slice((page - 1) * pageSize, page * pageSize), totalCount: rows.length };
  }

  /** Records the value write exactly as the page sent it. */
  async upsertValue(name: string, projectId: string | null, assetTypeName: Exclude<AssetTypeName, 'Credential'>, value: string | null, createOnly?: boolean, isSecret?: boolean): Promise<void> {
    this.record('upsertValue', [name, projectId, assetTypeName, value, createOnly, isSecret]);
  }

  /** Records the credential pointer write. */
  async upsertCredentialPointer(name: string, projectId: string | null, targetType: string, scopeName: string, createOnly?: boolean, kind?: string): Promise<void> {
    this.record('upsertCredentialPointer', kind === undefined ? [name, projectId, targetType, scopeName, createOnly] : [name, projectId, targetType, scopeName, createOnly, kind]);
  }

  /** Records the delete. */
  async deleteAsset(name: string, projectId: string | null): Promise<void> {
    this.record('deleteAsset', [name, projectId]);
  }
}

/** A configurable fake `IPersonaClient`: serves fixed personas, records assign/revoke. */
export class FakePersonaClient extends RecordingFake implements IPersonaClient {
  personas: Persona[];
  assigned: Persona[];

  /**
   * @param personas What `listPersonas` returns.
   * @param assigned What `listAssigned` returns for any user.
   */
  constructor(personas: Persona[] = [], assigned: Persona[] = []) {
    super();
    this.personas = personas;
    this.assigned = assigned;
  }

  /** @returns The configured personas. */
  async listPersonas(): Promise<Persona[]> {
    this.record('listPersonas', []);
    return this.personas;
  }

  /** @returns The configured assigned personas. */
  async listAssigned(userId: string): Promise<Persona[]> {
    this.record('listAssigned', [userId]);
    return this.assigned;
  }

  /** Records the grant (or throws the scripted error). */
  async assign(userId: string, personaRoleId: string): Promise<void> {
    this.record('assign', [userId, personaRoleId]);
  }

  /** Records the revoke (or throws the scripted error). */
  async revoke(userId: string, personaRoleId: string): Promise<void> {
    this.record('revoke', [userId, personaRoleId]);
  }
}

/** A configurable fake `IAdminUsersClient`: serves fixed users, holders and directory, filters users by search text. */
export class FakeAdminUsersClient extends RecordingFake implements IAdminUsersClient {
  users: AdminUser[];
  holders: PersonaHolders[];
  directory: DirectoryMember[];

  /**
   * @param users What `listUsers` returns (filtered by the search text).
   * @param holders What `listPersonaHolders` returns.
   * @param directory What `listDirectory` returns.
   */
  constructor(users: AdminUser[] = [], holders: PersonaHolders[] = [], directory: DirectoryMember[] = []) {
    super();
    this.users = users;
    this.holders = holders;
    this.directory = directory;
  }

  /** @returns The users whose name or email contains the search text (case-insensitive). */
  async listUsers(search?: string): Promise<AdminUser[]> {
    this.record('listUsers', [search]);
    const q = (search ?? '').trim().toLowerCase();
    return q ? this.users.filter((u) => u.displayName.toLowerCase().includes(q) || u.email.toLowerCase().includes(q)) : this.users;
  }

  /** Records the page request and returns one slice of the users matching the search, with the count of all matches. */
  async listUsersPage(search: string | undefined, page: number, pageSize: number): Promise<Paged<AdminUser>> {
    this.record('listUsersPage', [search, page, pageSize]);
    const q = (search ?? '').trim().toLowerCase();
    const rows = q ? this.users.filter((u) => u.displayName.toLowerCase().includes(q) || u.email.toLowerCase().includes(q)) : this.users;
    return { items: rows.slice((page - 1) * pageSize, page * pageSize), totalCount: rows.length };
  }

  /** @returns The configured persona holders. */
  async listPersonaHolders(): Promise<PersonaHolders[]> {
    this.record('listPersonaHolders', []);
    return this.holders;
  }

  /** @returns The configured name-only directory. */
  async listDirectory(): Promise<DirectoryMember[]> {
    this.record('listDirectory', []);
    return this.directory;
  }
}

/** A configurable fake `IDashboardClient`: serves a fixed summary and project metrics. */
export class FakeDashboardClient extends RecordingFake implements IDashboardClient {
  summary: DashboardSummary;
  metrics: ProjectMetricsSummary;
  daily: DashboardDaily = { days: [] };

  /**
   * @param summary What `getSummary` returns.
   * @param metrics What `getProjectMetrics` returns.
   */
  constructor(summary: DashboardSummary, metrics: ProjectMetricsSummary) {
    super();
    this.summary = summary;
    this.metrics = metrics;
  }

  /** @returns The configured summary. */
  async getSummary(windowDays: number, projectId?: string | null): Promise<DashboardSummary> {
    this.record('getSummary', [windowDays, projectId]);
    return this.summary;
  }

  /** @returns The configured project metrics. */
  async getProjectMetrics(projectId: string): Promise<ProjectMetricsSummary> {
    this.record('getProjectMetrics', [projectId]);
    return this.metrics;
  }

  /** @returns `daily` (default: no days). */
  async getDaily(days: 7 | 30, projectId?: string | null): Promise<DashboardDaily> {
    this.record('getDaily', [days, projectId]);
    return this.daily;
  }
}
