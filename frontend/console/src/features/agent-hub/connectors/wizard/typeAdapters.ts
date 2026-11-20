/**
 * File: typeAdapters.ts
 * Added 2026-11-19 (build-connection-wizard part B). The per-type ADAPTER seam of the connection wizard. The Details form is
 * drawn from the type's schema and the Test and Discover steps from its declared options, but a data engine still has a few
 * type-specific facts: which form fields show for the values chosen so far, how its Details values become the save body, how
 * they are checked, and how a saved details record maps back to form values. Those facts live in ONE adapter per engine,
 * found by `adapterFor(card)`, so the wizard has no `if (sql-server)` scattered through it and the document, file and MCP
 * engines plug in by adding an adapter here. The REST (HttpApi) type has no adapter: it uses the generic mapping.
 */
import type { ConnectionTypeCard, RelationalDetails, WizardSaveInput } from '@/shared/api/IConnectionWizardClient';
import { relationalAdapter } from './relationalAdapter';
import type { DetailsValues } from './wizardModel';

/** The Discover choice a data engine's save carries after Discover: the finished job and the keys ticked. */
export interface DiscoverySelection {
  jobId: string;
  keys: string[];
}

/** What one data engine adds to the generic wizard. */
export interface ConnectionTypeAdapter {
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
  toDetails(values: DetailsValues): RelationalDetails;
  /** Form values for a stored details record. */
  fromDetails(details: RelationalDetails): DetailsValues;
  /** The field names a saved connection's Details tab edits (the rest are fixed after the first save). */
  detailFieldNames: readonly string[];
  /** Summary rows for the Review step, in plain words. */
  reviewRows(values: DetailsValues): [string, string][];
}

const ADAPTERS: readonly ConnectionTypeAdapter[] = [relationalAdapter];

/**
 * Finds the adapter of a card's engine.
 * @param card The chosen type card (or null).
 * @returns The adapter, or null for a type that uses the generic (HTTP) mapping.
 */
export function adapterFor(card: Pick<ConnectionTypeCard, 'engine'> | null | undefined): ConnectionTypeAdapter | null {
  return (card?.engine && ADAPTERS.find((a) => a.engine === card.engine)) || null;
}
