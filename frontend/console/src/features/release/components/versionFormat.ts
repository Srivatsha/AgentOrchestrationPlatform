// File: versionFormat.ts
// Small pure display helpers shared by the version-history and promotion panels.

/**
 * Parses a timestamp from the Registry as UTC.
 *
 * Why: the Registry stores UTC `DATETIME2` values, and .NET serializes a `DateTime` read back from
 * SQL Server with `Kind=Unspecified` WITHOUT a trailing "Z". `new Date("2026-11-01T10:00:00")` then
 * interprets it as local time and shows every version hours off. If no zone designator is present
 * we add "Z" so it is read as the UTC instant it really is.
 */
export function parseUtc(value: string): Date {
  const hasZone = /(Z|[+-]\d{2}:?\d{2})$/i.test(value);
  return new Date(hasZone ? value : `${value}Z`);
}

/** Formats a Registry timestamp for display in the viewer's locale and zone. */
export function formatWhen(value: string | null): string {
  if (!value) return '-';
  const date = parseUtc(value);
  return Number.isNaN(date.getTime()) ? value : date.toLocaleString();
}

/** Shows an author as their display name when resolvable, otherwise a short, non-leaking id prefix. */
export function authorLabel(displayName: string | null, id: string): string {
  return displayName && displayName.trim() ? displayName : `user ${id.slice(0, 8)}`;
}
