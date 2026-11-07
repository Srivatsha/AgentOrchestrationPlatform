/**
 * File: fakeClients.ts
 * Hand-written fakes implementing `IWorkflowRunReadClient`/`IApprovalClient` directly, for
 * component tests to inject via `ClientProvider`'s `clients` prop. Per this chunk's Definition
 * of Done, component tests mock these interfaces -- never the network layer (no MSW, no fetch
 * mocking) -- so these fakes are the one and only test double component tests should need.
 *
 * Fields are assigned explicitly in the constructor body rather than via parameter-property
 * shorthand, because this project's `erasableSyntaxOnly` TS setting (which guarantees every
 * TypeScript-only construct erases to nothing at compile time) forbids that shorthand.
 */
import type { IApprovalClient } from '../api/IApprovalClient';
import type { IWorkflowRunReadClient } from '../api/IWorkflowRunReadClient';
import type { ApprovalDecision, ApprovalTask, ApprovalTaskDetail, RunDetail, RunSummaryPage } from '../api/types';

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
  details?: Record<string, ApprovalTaskDetail>;
  pendingError?: Error;
  resolvedError?: Error;
  detailError?: Error;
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
