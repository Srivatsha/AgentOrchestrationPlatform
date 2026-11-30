// File: dates.ts
// Strict ISO 8601 date parsing and formatting for the Calculate engine (TypeScript port of IsoDates.cs). Hand-written: no Date.parse, no locale, so the Console accepts and
// rejects exactly the same text as the server. Accepted: yyyy-MM-dd (midnight UTC) and yyyy-MM-ddTHH:mm:ss[.f to .fff](Z or +HH:mm or -HH:mm). A date is held as whole
// milliseconds since 1970-01-01T00:00:00Z (a plain integer number), valid for years 0001 to 9999.

const MS_PER_DAY = 86_400_000;
/** The first instant the engine accepts: 0001-01-01T00:00:00Z. */
const MIN_MS = -62_135_596_800_000;
/** The last instant the engine accepts: 9999-12-31T23:59:59.999Z. */
const MAX_MS = 253_402_300_799_999;

/** True when the count characters from start exist and are all ASCII digits. */
function digits(text: string, start: number, count: number): boolean {
  for (let i = start; i < start + count; i++) {
    const c = text[i];
    if (c === undefined || c < '0' || c > '9') return false;
  }
  return true;
}

/** Reads count ASCII digits from start as an integer (the caller has checked them). */
function num(text: string, start: number, count: number): number {
  let v = 0;
  for (let i = start; i < start + count; i++) v = v * 10 + (text.charCodeAt(i) - 48);
  return v;
}

/** Days since 1970-01-01 of a proleptic Gregorian civil date (month 1-12). */
function daysFromCivil(y: number, m: number, d: number): number {
  const yy = m <= 2 ? y - 1 : y;
  const era = Math.floor(yy / 400);
  const yoe = yy - era * 400;
  const doy = Math.floor((153 * (m + (m > 2 ? -3 : 9)) + 2) / 5) + d - 1;
  const doe = yoe * 365 + Math.floor(yoe / 4) - Math.floor(yoe / 100) + doy;
  return era * 146097 + doe - 719468;
}

/** The civil date (year, month 1-12, day) of a day count since 1970-01-01. */
function civilFromDays(z0: number): { y: number; m: number; d: number } {
  const z = z0 + 719468;
  const era = Math.floor(z / 146097);
  const doe = z - era * 146097;
  const yoe = Math.floor((doe - Math.floor(doe / 1460) + Math.floor(doe / 36524) - Math.floor(doe / 146096)) / 365);
  const y = yoe + era * 400;
  const doy = doe - (365 * yoe + Math.floor(yoe / 4) - Math.floor(yoe / 100));
  const mp = Math.floor((5 * doy + 2) / 153);
  const d = doy - Math.floor((153 * mp + 2) / 5) + 1;
  const m = mp < 10 ? mp + 3 : mp - 9;
  return { y: m <= 2 ? y + 1 : y, m, d };
}

/** The number of days in a month of a year. */
function daysInMonth(y: number, m: number): number {
  if (m === 2) return (y % 4 === 0 && y % 100 !== 0) || y % 400 === 0 ? 29 : 28;
  return m === 4 || m === 6 || m === 9 || m === 11 ? 30 : 31;
}

/**
 * Parses an ISO 8601 date or date-time (accepted forms in the file header).
 * @param text The text.
 * @returns The instant in whole milliseconds since 1970-01-01T00:00:00Z, or null when the text is not an accepted form or not a real date and time.
 * @remarks Steps: check the fixed date layout with ASCII digits; stop with midnight when the text is the date alone; otherwise read T, hh:mm:ss, an optional fraction of 1 to 3 digits and a Z or hh:mm offset; refuse impossible dates, hour 24, second 60; apply the offset and refuse years outside 1 to 9999.
 */
export function parseIsoDate(text: string): number | null {
  if (text.length < 10 || !digits(text, 0, 4) || text[4] !== '-' || !digits(text, 5, 2) || text[7] !== '-' || !digits(text, 8, 2)) return null;
  const year = num(text, 0, 4);
  const month = num(text, 5, 2);
  const day = num(text, 8, 2);
  if (year < 1 || month < 1 || month > 12 || day < 1 || day > daysInMonth(year, month)) return null;
  const dayMs = daysFromCivil(year, month, day) * MS_PER_DAY;
  if (text.length === 10) return dayMs;
  if (text.length < 20 || text[10] !== 'T' || !digits(text, 11, 2) || text[13] !== ':' || !digits(text, 14, 2) || text[16] !== ':' || !digits(text, 17, 2)) return null;
  const hour = num(text, 11, 2);
  const minute = num(text, 14, 2);
  const second = num(text, 17, 2);
  if (hour > 23 || minute > 59 || second > 59) return null;
  let index = 19;
  let millis = 0;
  if (text[index] === '.') {
    index++;
    const start = index;
    while (index < text.length && text[index]! >= '0' && text[index]! <= '9') index++;
    const length = index - start;
    if (length < 1 || length > 3) return null;
    millis = num(text, start, length) * (length === 1 ? 100 : length === 2 ? 10 : 1);
  }
  let offsetMinutes = 0;
  if (index >= text.length) return null;
  if (text[index] === 'Z' && index === text.length - 1) {
    // UTC.
  } else if ((text[index] === '+' || text[index] === '-') && text.length - index === 6 && digits(text, index + 1, 2) && text[index + 3] === ':' && digits(text, index + 4, 2)) {
    const offsetHours = num(text, index + 1, 2);
    const offsetPart = num(text, index + 4, 2);
    if (offsetHours > 23 || offsetPart > 59) return null;
    offsetMinutes = (offsetHours * 60 + offsetPart) * (text[index] === '-' ? -1 : 1);
  } else {
    return null;
  }
  const ms = dayMs + ((hour * 60 + minute) * 60 + second) * 1000 + millis - offsetMinutes * 60_000;
  return ms < MIN_MS || ms > MAX_MS ? null : ms;
}

/** Pads a number with leading zeros. */
function pad(n: number, width: number): string {
  return String(n).padStart(width, '0');
}

/**
 * Formats an instant as ISO 8601 UTC: yyyy-MM-ddTHH:mm:ss, then .fff (trailing zeros trimmed) only when the milliseconds are not zero, then Z.
 * @param ms The instant in milliseconds since the epoch.
 * @returns The canonical text.
 */
export function formatIsoDate(ms: number): string {
  const days = Math.floor(ms / MS_PER_DAY);
  const rest = ms - days * MS_PER_DAY;
  const { y, m, d } = civilFromDays(days);
  const hh = Math.floor(rest / 3_600_000);
  const mm = Math.floor((rest % 3_600_000) / 60_000);
  const ss = Math.floor((rest % 60_000) / 1000);
  const milli = rest % 1000;
  let text = `${pad(y, 4)}-${pad(m, 2)}-${pad(d, 2)}T${pad(hh, 2)}:${pad(mm, 2)}:${pad(ss, 2)}`;
  if (milli !== 0) text += '.' + pad(milli, 3).replace(/0+$/, '');
  return text + 'Z';
}

/**
 * Formats the UTC date of an instant as yyyy-MM-dd.
 * @param ms The instant.
 * @returns The date text.
 */
export function formatDateOnly(ms: number): string {
  const { y, m, d } = civilFromDays(Math.floor(ms / MS_PER_DAY));
  return `${pad(y, 4)}-${pad(m, 2)}-${pad(d, 2)}`;
}

/**
 * The whole days from a to b, truncated toward zero (negative when b is before a).
 * @param a The first instant (ms).
 * @param b The second instant (ms).
 * @returns The signed whole days.
 */
export function daysBetween(a: number, b: number): number {
  const diff = b - a;
  const days = Math.trunc(diff / MS_PER_DAY);
  return days === 0 ? 0 : days;
}
