/**
 * File: capabilityWords.ts
 * Added 2026-12-02 (build-capabilities-17d). The plain words and small rules the capability screens share, and nothing else:
 *  - the plain sentence for each server refusal code (`CAPABILITY_*` and `SECURE_TEXT_*`), falling back to the server's own message for any
 *    code not listed here (so a new server code is still shown, never swallowed);
 *  - which field of the Add a capability dialog a refusal's path belongs to, and which declaration it names;
 *  - the "a second person must publish" decision, made from the server's capability list (a Write operation, or secure text), failing closed
 *    for a capability or operation the list does not know;
 *  - the one icon per engine, with a neutral fallback for an engine this file does not know.
 * No capability name, operation, description, read or write class or availability is written here: all of that comes from
 * `GET /api/v1/capability-types` (owner rule 2026-12-02, catalogs are data). The only operation key named is the secure-text rule's.
 */
import type { ComponentType } from 'react';
import type { ApiErrorItem } from '@/shared/api/errors';
import type { AgentCapability, CapabilityOperationType, CapabilityType } from '@/shared/api/ICapabilityTypesClient';
import { IconCode, IconConnections, IconGlobe, IconTable } from '@/shared/ui/icons';

/**
 * The operation key the server's secure-text rule names (the server refuses secure text unless this operation is allowed:
 * CapabilityRegistry.TypeIntoOperationKey, SECURE_TEXT_NEEDS_TYPE). It is a rule of the server, not a list that grows, so it is the one
 * operation key written in the Console. Whether a capability takes secure text at all comes from the list (`supportsSecureText`).
 */
export const SECURE_TEXT_OPERATION_KEY = 'type_into';

/** The plain sentence for each refusal code the server can send for a capability declaration. Anything else shows the server's message. */
const REFUSAL_WORDS: Readonly<Record<string, string>> = {
  CAPABILITY_UNKNOWN: 'The platform does not offer this capability.',
  CAPABILITY_NOT_AVAILABLE: 'This capability is not available on this platform yet.',
  CAPABILITY_OPERATION_DISABLED: 'An action you picked has been turned off. Untick it.',
  CAPABILITY_DUPLICATE: 'This agent already uses this capability. A capability can use one connection only, so edit the existing one.',
  CAPABILITY_CONNECTION_REQUIRED: 'Choose the connection this capability uses.',
  CAPABILITY_CONNECTION_NOT_ALLOWED: 'This capability uses no connection. Leave the connection empty.',
  CAPABILITY_CONNECTION_NOT_FOUND: 'That connection was not found. Choose one from the list.',
  CAPABILITY_CONNECTION_INACTIVE: 'That connection is archived or not approved yet. Choose an approved connection.',
  CAPABILITY_ENGINE_MISMATCH: 'That connection is the wrong kind for this capability. Choose one of the matching kind.',
  CAPABILITY_OPERATIONS_REQUIRED: 'Tick at least one action.',
  CAPABILITY_OPERATION_UNKNOWN: 'One of the actions does not belong to this capability. Untick it.',
  CAPABILITY_OPERATION_DUPLICATE: 'An action is listed twice. Untick the repeat.',
  SECURE_TEXT_NOT_SUPPORTED: 'This capability cannot sign in with a stored login.',
  SECURE_TEXT_NEEDS_TYPE: 'Signing in with a stored login needs the typing action. Tick it, or choose no login.',
  SECURE_TEXT_INVALID: 'Choose the stored login again.',
  OPERATION_NOT_AVAILABLE: 'One of the actions is not available on this platform yet. Untick it.',
  OPERATION_NOT_PLANNED: 'One of the actions is not available on this platform yet. Untick it.',
};

/**
 * Words one server refusal.
 * @param code The refusal's stable code.
 * @param serverMessage The server's own sentence for it (shown when the code is not in the list above).
 * @returns The plain sentence.
 */
export function capabilityRefusalMessage(code: string, serverMessage: string): string {
  return REFUSAL_WORDS[code] ?? serverMessage;
}

/** The fields of the Add a capability dialog a refusal can belong to. `general` is a refusal that names no single field. */
export type CapabilityField = 'capability' | 'connection' | 'operations' | 'secureText' | 'general';

/**
 * Finds the declaration and the field a refusal's path names.
 * @param path The server's masked path, for example `capabilities[1].connectionId`.
 * @returns The declaration's index (null when the path names none) and its dialog field.
 * @remarks Steps: read the index from `capabilities[n]`; map the member after it (`capabilityKey`, `connectionId`, `allowedOperations`, `secureTextAssetName`) to a field; anything else is `general`.
 */
export function refusalTarget(path: string): { index: number | null; field: CapabilityField } {
  const match = /^capabilities\[(\d+)\](?:\.(\w+))?/.exec(path);
  if (!match) return { index: null, field: 'general' };
  const member = match[2];
  const field: CapabilityField =
    member === 'capabilityKey' ? 'capability' : member === 'connectionId' ? 'connection' : member === 'allowedOperations' ? 'operations' : member === 'secureTextAssetName' ? 'secureText' : 'general';
  return { index: Number(match[1]), field };
}

/**
 * Picks the refusals of one declaration, worded.
 * @param errors The problems of a refused save.
 * @param index The declaration's position in the saved list.
 * @returns For each field, the plain sentences (the same sentence is not repeated).
 */
export function refusalsFor(errors: readonly ApiErrorItem[], index: number): Record<CapabilityField, string[]> {
  const out: Record<CapabilityField, string[]> = { capability: [], connection: [], operations: [], secureText: [], general: [] };
  for (const e of errors) {
    const target = refusalTarget(e.path);
    if (target.index !== index) continue;
    const text = capabilityRefusalMessage(e.code, e.message);
    if (!out[target.field].includes(text)) out[target.field].push(text);
  }
  return out;
}

/**
 * Finds the operation a declaration names in the server's list.
 * @param type The capability type, or undefined when the list does not know it.
 * @param key The operation key.
 * @returns The operation, or undefined.
 */
export function findOperation(type: CapabilityType | undefined, key: string): CapabilityOperationType | undefined {
  return type?.operations.find((o) => o.key === key);
}

/** True when the operation changes data. Fails closed: an operation the list does not know is treated as a write. */
export function isWriteOperation(op: CapabilityOperationType | undefined): boolean {
  return op === undefined || op.sideEffect !== 'Read';
}

/**
 * Names what makes a set of declarations need a second person to publish.
 * @param capabilities The declared capabilities.
 * @param types The server's capability list.
 * @param secureTextLabel The word for "signing in with a stored login" in the sentence.
 * @returns The display names of the write operations (once each), plus the secure-text label when any declaration signs in. Empty means no second person is needed.
 * @remarks Steps: for each declaration, add the name of every allowed operation that is a Write (unknown ones fail closed and show their key); add the label once when secure text is set.
 */
export function secondPersonReasons(capabilities: readonly AgentCapability[], types: readonly CapabilityType[], secureTextLabel = 'Sign in'): string[] {
  const names: string[] = [];
  let signsIn = false;
  for (const cap of capabilities) {
    const type = types.find((t) => t.key === cap.capabilityKey);
    for (const key of cap.allowedOperations) {
      const op = findOperation(type, key);
      if (isWriteOperation(op)) {
        const name = op?.name ?? key;
        if (!names.includes(name)) names.push(name);
      }
    }
    if (cap.secureTextAssetName && cap.secureTextAssetName.trim() !== '') signsIn = true;
  }
  if (signsIn) names.push(secureTextLabel);
  return names;
}

/**
 * Words the second-person notice.
 * @param reasons The names from {@link secondPersonReasons}.
 * @returns The bold lead ("Click and Type change data.") and the rest, or null when no second person is needed.
 */
export function secondPersonSentence(reasons: readonly string[]): { lead: string; rest: string } | null {
  if (reasons.length === 0) return null;
  const list = reasons.length === 1 ? reasons[0] : `${reasons.slice(0, -1).join(', ')} and ${reasons[reasons.length - 1]}`;
  return { lead: `${list} ${reasons.length === 1 ? 'changes' : 'change'} data.`, rest: 'A second person must publish this version.' };
}

/** Joins names the way a sentence does: "A", "A and B", "A, B and C". */
export function joinNames(names: readonly string[]): string {
  return names.length <= 1 ? (names[0] ?? '') : `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}`;
}

/** An icon component taking a size. */
export type EngineIconComponent = ComponentType<{ size?: number }>;

/** One icon per engine (the engine names the server's list carries). A capability with no engine, or an engine not listed, gets the neutral icon. */
const ENGINE_ICONS: Readonly<Record<string, EngineIconComponent>> = {
  Browser: IconGlobe,
  Relational: IconTable,
};

/**
 * Picks the icon for a capability's engine.
 * @param engine The engine from the capability list, or null for a capability with no connection.
 * @returns The engine's icon; a neutral icon when there is no engine, and the generic connection icon for an engine with no icon of its own.
 */
export function engineIcon(engine: string | null | undefined): EngineIconComponent {
  if (!engine) return IconCode;
  return ENGINE_ICONS[engine] ?? IconConnections;
}
