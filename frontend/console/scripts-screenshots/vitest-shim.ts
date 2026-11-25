/**
 * File: vitest-shim.ts
 * Dev-only screenshot harness (build-console-polish). The shared test fixtures call `vi.fn().mockResolvedValue(...)` from
 * vitest; this tiny stand-in lets the same fixtures run in a browser so screenshots use the exact sample data of the tests.
 * It is aliased in for `vitest` by `vite.config.ts` in this folder only and is never part of the shipped Console.
 */

/** A minimal chainable mock function (calls are not recorded; the harness only needs the answers). */
export interface ShimMock {
  (...args: unknown[]): unknown;
  mockResolvedValue(value: unknown): ShimMock;
  mockRejectedValue(value: unknown): ShimMock;
  mockReturnValue(value: unknown): ShimMock;
  mockImplementation(impl: (...args: unknown[]) => unknown): ShimMock;
}

/**
 * Makes one mock function.
 * @param impl Optional starting implementation.
 * @returns The callable mock with the chainable setters the fixtures use.
 */
function makeFn(impl?: (...args: unknown[]) => unknown): ShimMock {
  let current = impl;
  const f = ((...args: unknown[]) => (current ? current(...args) : undefined)) as ShimMock;
  f.mockResolvedValue = (v) => {
    current = () => Promise.resolve(v);
    return f;
  };
  f.mockRejectedValue = (v) => {
    current = () => Promise.reject(v);
    return f;
  };
  f.mockReturnValue = (v) => {
    current = () => v;
    return f;
  };
  f.mockImplementation = (i) => {
    current = i;
    return f;
  };
  return f;
}

/** The `vi` object the fixtures import. */
export const vi = { fn: makeFn };
export type Mock = ShimMock;
