/**
 * File: weekWindow.ts
 * Pure helpers for the Approvals summary: where "this week" starts for the signed-in user, and how a duration is worded. The week starts on Monday
 * at 00:00 in the user's own time zone (the browser's); the server is only told the instant, so the boundary follows the user's zone and a daylight-saving
 * change inside the week is handled by the calendar arithmetic of `Date` (local midnight, not "seven times 24 hours").
 */

/**
 * Finds the start of the current week: the most recent Monday at 00:00 local time.
 * @param now The current moment.
 * @returns A Date at local Monday 00:00 on or before `now`.
 * @remarks
 * Steps:
 * 1. Take the local calendar day of `now` and its weekday (Sunday is 0).
 * 2. Go back to Monday: Monday 0 days, Tuesday 1 ... Sunday 6.
 * 3. Build local midnight of that day through the Date constructor so the zone and daylight saving apply.
 */
export function startOfWeekLocal(now: Date): Date {
  const daysSinceMonday = (now.getDay() + 6) % 7;
  return new Date(now.getFullYear(), now.getMonth(), now.getDate() - daysSinceMonday, 0, 0, 0, 0);
}

/**
 * Words a duration for the "completed this week" card.
 * @param seconds Seconds, or null when nothing was decided.
 * @returns "2 h 10 min", "45 min", "under 1 min", or "no decisions yet" for null.
 * @remarks Steps: null means none; under a minute is "under 1 min"; below an hour is whole minutes; otherwise hours and the remaining minutes (rounded to the nearest minute).
 */
export function formatDecisionTime(seconds: number | null): string {
  if (seconds === null) return 'no decisions yet';
  const totalMinutes = Math.round(seconds / 60);
  if (seconds < 60) return 'under 1 min';
  if (totalMinutes < 60) return `${totalMinutes} min`;
  const hours = Math.floor(totalMinutes / 60);
  const minutes = totalMinutes % 60;
  return minutes === 0 ? `${hours} h` : `${hours} h ${minutes} min`;
}
