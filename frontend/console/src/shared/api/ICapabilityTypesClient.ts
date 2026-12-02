/**
 * File: ICapabilityTypesClient.ts
 * Added 2026-12-02 (build-capabilities-17d). The Console's contract for the capability list the server offers
 * (`GET /api/v1/capability-types`, permission agents.view) and the shape of one capability an agent version declares.
 * Everything a screen shows about a capability (its name, what it does, its operations, which operations change data, which are
 * turned off, whether the platform can run it yet, whether it takes a connection or secure text) comes from this one read. Nothing in
 * the Console lists capability names or operations. Shapes mirror the Platform API's camelCase JSON. No member holds a secret:
 * a declaration names a connection by id and an optional Credential asset by NAME only.
 */

/** One operation of a capability type, as the server lists it. */
export interface CapabilityOperationType {
  key: string;
  name: string;
  /** "Read" or "Write": a Write operation changes data in the other system. */
  sideEffect: 'Read' | 'Write' | string;
  description: string;
  /** False means a new declaration of this operation is refused; a version that already holds it shows it as turned off. */
  isEnabled: boolean;
}

/** One capability type the platform lists. */
export interface CapabilityType {
  key: string;
  name: string;
  description: string;
  /** The engine type a connection must have (for example Browser or Relational), or null when the capability uses no connection. */
  engine: string | null;
  requiresConnection: boolean;
  /** True when a Credential asset NAME may be fixed for typing a login (the server's rule: only together with its type-text operation). */
  supportsSecureText: boolean;
  /** False means the platform has no run-time adapter yet: listed, but it cannot be declared. */
  isAvailable: boolean;
  operations: CapabilityOperationType[];
}

/** One capability an agent version declares ("may use Browser on Vendor Portal"). Names and ids only. */
export interface AgentCapability {
  capabilityKey: string;
  /** The one fixed connection, or null for a capability that uses none. */
  connectionId: string | null;
  allowedOperations: string[];
  /** The NAME of a Credential asset the builder fixes for typing a login, or null/absent. Never a value. */
  secureTextAssetName?: string | null;
  /** Server-set: true when this declaration needs a second person to publish. The Console decides again from the capability list. */
  requiresChecker?: boolean;
}

/** Read access to the capability list. Rejects with an `ApiError` (a 403 has kind `forbidden`). */
export interface ICapabilityTypesClient {
  /** Lists every capability type with its operations. */
  listTypes(): Promise<CapabilityType[]>;
}
