/**
 * File: Pager.tsx
 * The one shared pager for every Console grid (build-console-pagination). It shows "Showing 1-25 of 340",
 * a page-size picker (25, 50 or 100) and first, previous, next and last buttons inside a labelled `nav`
 * landmark. The page and page size live in the URL (`page`, `pageSize`) so Back and shared links work; a
 * `paramPrefix` lets two pagers share one page (for example the pending and resolved lists). Hand-built on the
 * shared button classes and tokens; no third-party library.
 *
 * Two ways to use it:
 * - Client-side (small lists already loaded): `const paging = usePaging(rows.length, { resetKey })`, render
 *   `paging.slice(rows)` and `<Pager paging={paging} label="..." />`.
 * - Server-side lists (approvals, users, assets, project members, agents, tools): `useServerPaging` (used through
 *   `hooks/usePagedQuery`) reads the page and size from the URL, the list asks the server for exactly that page, and
 *   `server.paging(totalCount)` builds the same `paging` object from the server's `totalCount`.
 * Changing `resetKey` (the filter text, say) sends the list back to page 1.
 * Cursor-paged lists without a total (the run list) pass `{ hasMore }` to `server.paging(total, { hasMore })`: the bar then reads
 * "Showing 51-100, more available" and has no Last button.
 */
import { useEffect, useRef } from 'react';
import { useSearchParams } from 'react-router-dom';
import { Button } from './Button';

/** The page sizes a user may pick. */
export const PAGE_SIZES = [25, 50, 100] as const;

/** The default page size. */
export const DEFAULT_PAGE_SIZE = 25;

/** The paging state a list renders from and a {@link Pager} controls. */
export interface Paging {
  /** Current 1-based page, already clamped to the available pages. */
  page: number;
  /** Rows per page (25, 50 or 100). */
  pageSize: number;
  /** Rows across all pages. */
  totalCount: number;
  /** Number of pages (at least 1). */
  pageCount: number;
  /** 1-based number of the first row shown (0 when the list is empty). */
  from: number;
  /** 1-based number of the last row shown (0 when the list is empty). */
  to: number;
  /** Goes to a page (clamped), keeping every other URL parameter. */
  setPage(page: number): void;
  /** Changes the page size and returns to page 1. */
  setPageSize(size: number): void;
  /** Cuts the current page out of a fully loaded list. */
  slice<T>(rows: readonly T[]): T[];
  /**
   * True for a cursor-paged list whose total the server does not report (the run list): `totalCount` then counts only rows up to and
   * including a page known to exist after this one, so the bar says "more available" and has no Last button.
   */
  hasMore?: boolean;
}

/** Options of {@link usePaging}. */
export interface UsePagingOptions {
  /** Prefix for the URL parameters (`orders-page`), so several pagers can share a page. Default none. */
  paramPrefix?: string;
  /** When this value changes the list returns to page 1 (pass the active filter text). */
  resetKey?: string;
  /** Page size used when the URL has none (default 25). */
  defaultPageSize?: number;
}

/** Reads a positive integer from a URL parameter, or null. */
function positiveInt(raw: string | null): number | null {
  if (raw === null) return null;
  const n = Number(raw);
  return Number.isInteger(n) && n >= 1 ? n : null;
}

/** The URL-held page request plus a builder for the full {@link Paging} once the total is known. */
export interface ServerPaging {
  /** Requested 1-based page, as in the URL (not clamped: the total is not known before the request is made). */
  page: number;
  /** Requested rows per page (25, 50 or 100). */
  pageSize: number;
  /** Builds the {@link Paging} for a Pager once the server has reported the total. */
  paging(totalCount: number, options?: { hasMore?: boolean }): Paging;
}

/**
 * The shared URL paging state: reads `page` and `pageSize`, resets to page 1 when the reset key changes, and builds a
 * {@link Paging} for any total.
 * @param options See {@link UsePagingOptions}.
 * @returns The requested page and size, and a builder that clamps the page to the available pages.
 * @remarks
 * Steps:
 * 1. Read `page` and `pageSize` from the URL; an unknown size falls back to the default.
 * 2. Setters write the URL (page 1 is left out to keep it clean), replacing the entry for page-size and reset changes and
 *    pushing one for page moves so Back steps through pages.
 * 3. When `resetKey` changes after the first render, delete the page parameter (back to page 1).
 * 4. `paging(total)` clamps the page to 1..pageCount and derives the shown range.
 */
export function useServerPaging(options: UsePagingOptions = {}): ServerPaging {
  const { paramPrefix = '', resetKey, defaultPageSize = DEFAULT_PAGE_SIZE } = options;
  const pageKey = `${paramPrefix}page`;
  const sizeKey = `${paramPrefix}pageSize`;
  const [params, setParams] = useSearchParams();

  const rawSize = positiveInt(params.get(sizeKey));
  const pageSize = rawSize !== null && (PAGE_SIZES as readonly number[]).includes(rawSize) ? rawSize : defaultPageSize;
  const requestedPage = positiveInt(params.get(pageKey)) ?? 1;

  const firstReset = useRef(true);
  const lastKey = useRef(resetKey);
  useEffect(() => {
    if (firstReset.current) {
      firstReset.current = false;
      return;
    }
    if (lastKey.current === resetKey) return;
    lastKey.current = resetKey;
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        next.delete(pageKey);
        return next;
      },
      { replace: true },
    );
  }, [resetKey, pageKey, setParams]);

  const paging = (totalCount: number, pagingOptions: { hasMore?: boolean } = {}): Paging => {
    const pageCount = Math.max(1, Math.ceil(totalCount / pageSize));
    const page = Math.min(requestedPage, pageCount);

    const setPage = (target: number) => {
      const clamped = Math.min(Math.max(1, target), pageCount);
      const next = new URLSearchParams(params);
      if (clamped === 1) next.delete(pageKey);
      else next.set(pageKey, String(clamped));
      setParams(next);
    };

    const setPageSize = (size: number) => {
      const next = new URLSearchParams(params);
      next.delete(pageKey);
      if (size === defaultPageSize) next.delete(sizeKey);
      else next.set(sizeKey, String(size));
      setParams(next, { replace: true });
    };

    return {
      page,
      pageSize,
      totalCount,
      pageCount,
      from: totalCount === 0 ? 0 : (page - 1) * pageSize + 1,
      to: Math.min(page * pageSize, totalCount),
      setPage,
      setPageSize,
      slice: <T,>(rows: readonly T[]) => rows.slice((page - 1) * pageSize, page * pageSize),
      ...(pagingOptions.hasMore ? { hasMore: true } : {}),
    };
  };

  return { page: requestedPage, pageSize, paging };
}

/**
 * Holds paging state in the URL for one fully loaded list (client-side paging).
 * @param totalCount How many rows the list has across all pages.
 * @param options See {@link UsePagingOptions}.
 * @returns The {@link Paging} state and setters.
 * @remarks Steps: read the URL state with {@link useServerPaging} and build the paging for the known total (the page is clamped).
 */
export function usePaging(totalCount: number, options: UsePagingOptions = {}): Paging {
  return useServerPaging(options).paging(totalCount);
}

/**
 * Builds a {@link Paging} from state the caller holds itself (a server-paged list that keeps its page in component state,
 * such as the queue items panel, where several panels can be open at once so the URL cannot hold the page).
 * @param state The 1-based page, page size and total, plus the two setters.
 * @returns The same shape {@link usePaging} returns, so one {@link Pager} renders both.
 * @remarks Steps: clamp the page to the available pages, then derive the page count and the shown range.
 */
export function pagingFrom(state: {
  page: number;
  pageSize: number;
  totalCount: number;
  setPage(page: number): void;
  setPageSize(size: number): void;
}): Paging {
  const { pageSize, totalCount } = state;
  const pageCount = Math.max(1, Math.ceil(totalCount / pageSize));
  const page = Math.min(Math.max(1, state.page), pageCount);
  return {
    page,
    pageSize,
    totalCount,
    pageCount,
    from: totalCount === 0 ? 0 : (page - 1) * pageSize + 1,
    to: Math.min(page * pageSize, totalCount),
    setPage: (p) => state.setPage(Math.min(Math.max(1, p), pageCount)),
    setPageSize: state.setPageSize,
    slice: <T,>(rows: readonly T[]) => rows.slice((page - 1) * pageSize, page * pageSize),
  };
}

/** Props of {@link LoadMoreBar}. */
export interface LoadMoreBarProps {
  /** How many rows are loaded so far. */
  loaded: number;
  /** True when the server has more rows to fetch. */
  hasMore: boolean;
  /** True while the next batch loads. */
  loading: boolean;
  /** Fetches the next batch. */
  onLoadMore(): void;
  /** Accessible name of the nav landmark, e.g. "Runs pages". */
  label: string;
}

/**
 * The pager footer for cursor-paged lists (the run list), where the total is not known: the same bar and look as
 * {@link Pager}, with "Showing N" and a Load more button instead of page numbers.
 * @param props See {@link LoadMoreBarProps}.
 */
export function LoadMoreBar({ loaded, hasMore, loading, onLoadMore, label }: LoadMoreBarProps) {
  return (
    <nav aria-label={label} className="flex flex-wrap items-center justify-between gap-3 py-2 text-sm text-ink-soft">
      <p aria-live="polite" className="m-0">
        Showing {loaded}
        {hasMore ? ' so far' : ''}
      </p>
      {hasMore && (
        <Button size="sm" onClick={onLoadMore} disabled={loading}>
          {loading ? 'Loading…' : 'Load more'}
        </Button>
      )}
    </nav>
  );
}

/** Props of {@link Pager}. */
export interface PagerProps {
  /** The state from {@link usePaging}. */
  paging: Paging;
  /** Accessible name of the nav landmark, e.g. "Runs pages". Required. */
  label: string;
  /** Extra layout classes. */
  className?: string;
}

/**
 * Renders the pager bar. Renders nothing for an empty list.
 * @param props See {@link PagerProps}.
 * @remarks
 * Steps:
 * 1. Show the range text ("Showing 1-25 of 340") in a polite live region so a page change is announced.
 * 2. Show the page-size select and the four buttons; first and previous are disabled on page 1, next and last on the last page.
 */
export function Pager({ paging, label, className = '' }: PagerProps) {
  if (paging.totalCount === 0) return null;
  const atStart = paging.page <= 1;
  const atEnd = paging.page >= paging.pageCount;
  return (
    <nav aria-label={label} className={`flex flex-wrap items-center justify-between gap-3 py-2 text-sm text-ink-soft ${className}`}>
      <p aria-live="polite" className="m-0">
        {paging.hasMore ? `Showing ${paging.from}-${Math.min(paging.to, paging.page * paging.pageSize)}, more available` : `Showing ${paging.from}-${paging.to} of ${paging.totalCount}`}
      </p>
      <div className="flex items-center gap-2">
        <label className="flex items-center gap-1">
          <span>Rows per page</span>
          <select
            className="field-input w-auto py-1"
            value={paging.pageSize}
            onChange={(e) => paging.setPageSize(Number(e.target.value))}
          >
            {PAGE_SIZES.map((s) => (
              <option key={s} value={s}>
                {s}
              </option>
            ))}
          </select>
        </label>
        <span aria-hidden="true">
          {paging.hasMore ? `Page ${paging.page}` : `Page ${paging.page} of ${paging.pageCount}`}
        </span>
        <Button size="sm" aria-label="First page" disabled={atStart} onClick={() => paging.setPage(1)}>
          &laquo;
        </Button>
        <Button size="sm" aria-label="Previous page" disabled={atStart} onClick={() => paging.setPage(paging.page - 1)}>
          &lsaquo;
        </Button>
        <Button size="sm" aria-label="Next page" disabled={atEnd} onClick={() => paging.setPage(paging.page + 1)}>
          &rsaquo;
        </Button>
        <Button size="sm" aria-label="Last page" disabled={atEnd || paging.hasMore === true} title={paging.hasMore ? 'The last page is not known yet' : undefined} onClick={() => paging.setPage(paging.pageCount)}>
          &raquo;
        </Button>
      </div>
    </nav>
  );
}
