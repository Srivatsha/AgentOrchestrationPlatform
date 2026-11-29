/**
 * File: typeAdapters.ts
 * Added 2026-11-19 (build-connection-wizard part B). The per-type ADAPTER seam of the connection wizard. The Details form is
 * drawn from the type's schema and the Test and Discover steps from its declared options, but a data engine still has a few
 * type-specific facts: which form fields show for the values chosen so far, how its Details values become the save body, how
 * they are checked, and how a saved details record maps back to form values. Those facts live in ONE adapter per engine,
 * found by `adapterFor(card)`, so the wizard has no `if (sql-server)` scattered through it and the document, file and MCP
 * engines plug in by adding an adapter here. The REST (HttpApi) type has no adapter: it uses the generic mapping.
 * Updated 2026-11-26 (build-browser-connection-wizard): the Browser adapter is registered, with optional wording hooks (option labels, field groups, the no-login text) and a flag for an engine with no Discover step.
 * Updated 2026-11-20 (build-email-intake): the adapter is generic over its details record (SQL Server's `RelationalDetails`,
 * the mailbox's `MailboxDetails`), and carries the few wording facts the wizard needs per engine (the Details note, the
 * credential noun, the Review note and whether Review lists "what it will read"); the mailbox adapter is registered here.
 */
import type { ConnectionTypeCard, WizardSaveInput } from '@/shared/api/IConnectionWizardClient';
import type { ComponentType } from 'react';
import type { DetailsExtraProps } from './MailboxSendBlock';
import { browserAdapter } from './browserAdapter';
import { mailboxAdapter } from './mailboxAdapter';
import { relationalAdapter } from './relationalAdapter';
import type { DetailsValues } from './wizardModel';

/** The Discover choice a data engine's save carries after Discover: the finished job and the keys ticked. */
export interface DiscoverySelection {
  jobId: string;
  keys: string[];
}

/** What one data engine adds to the generic wizard. `D` is the engine's typed details record. */
export interface ConnectionTypeAdapter<D = unknown> {
  /** The engine name the card declares (`card.engine`). */
  engine: string;
  /** The credential scope target type the picker lists and the save names. */
  scopeTargetType: string;
  /** The picker's "no credential" option text. */
  noScopeLabel: string;
  /** Says whether a form field is shown for the current values (a field that is hidden is not checked or sent). */
  isFieldVisible(fieldName: string, values: DetailsValues): boolean;
  /** Adds a plain tag to a field's label, such as "Development only", or returns the label unchanged. */
  fieldLabel(fieldName: string, label: string): string;
  /** Extra checks beyond the schema's, keyed by field name. */
  validate(values: DetailsValues): Record<string, string>;
  /** The type-specific members of the save body (everything except name, description and the credential). */
  toSaveBody(values: DetailsValues, discovery: DiscoverySelection | null): Partial<WizardSaveInput>;
  /** The typed details of the form values (for the details API). */
  toDetails(values: DetailsValues): D;
  /** Form values for a stored details record. */
  fromDetails(details: D): DetailsValues;
  /** The field names a saved connection's Details tab edits (the rest are fixed after the first save). */
  detailFieldNames: readonly string[];
  /** Summary rows for the Review step, in plain words. */
  reviewRows(values: DetailsValues): [string, string][];
  /** The credential in words for the Review step, such as "database login" (default). */
  credentialNoun?: string;
  /** Replaces the Details step's read-only note when the engine does more than read (a mailbox marks messages), or null for no note. */
  detailsNote?: string | null;
  /** Replaces the Review step's "Tools come after approval" notice (title and text), or null for none. */
  reviewNote?: { title: string; text: string } | null;
  /** True when Review has no "Will read" row (the engine's items are not tables or operations). */
  hidesReads?: boolean;
  /** Maps a select option to its plain words (Browser: "One per run"). */
  optionLabel?(fieldName: string, option: string): string;
  /** Names the group a field is drawn in (a fieldset legend), or null for none (Browser: Evidence). */
  fieldGroup?(fieldName: string): string | null;
  /** The Review row's words when no login is chosen (default "None chosen yet"). */
  noCredentialText?: string;
  /** True when the engine has no Discover step (Browser: decision B, no per-site tools). */
  skipsDiscover?: boolean;
  /** An extra section drawn under the schema fields of Details and of a saved connection's Details tab (Mailbox: "This connection can send email"). */
  extraSection?: ComponentType<DetailsExtraProps>;
}

/** An adapter whose details type is not known to the caller (the wizard's generic steps). */
// eslint-disable-next-line @typescript-eslint/no-explicit-any
export type AnyConnectionTypeAdapter = ConnectionTypeAdapter<any>;

const ADAPTERS: readonly AnyConnectionTypeAdapter[] = [relationalAdapter, mailboxAdapter, browserAdapter];

/**
 * Finds the adapter of a card's engine.
 * @param card The chosen type card (or null).
 * @returns The adapter, or null for a type that uses the generic (HTTP) mapping.
 */
export function adapterFor(card: Pick<ConnectionTypeCard, 'engine'> | null | undefined): AnyConnectionTypeAdapter | null {
  return (card?.engine && ADAPTERS.find((a) => a.engine === card.engine)) || null;
}
