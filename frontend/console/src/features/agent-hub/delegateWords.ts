/**
 * File: delegateWords.ts
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). The words the "Agents this agent may call" section uses that are not data from the server:
 * the short chip for an agent that cannot be added (from the server's refusal code; any code this map does not know gets the generic chip "Can't add",
 * and the reason line is always the server's own sentence), and the "Reads ... · returns ..." line built from the callee's schemas.
 */

/** The short chip per refusal code the picker route returns. Unknown codes use {@link REFUSAL_CHIP_FALLBACK}. */
const REFUSAL_CHIPS: Readonly<Record<string, string>> = {
  DELEGATE_NOT_READ_ONLY: 'Can write',
  DELEGATE_NOT_PUBLISHED: 'Not published',
  DELEGATE_SELF_PIN: 'This agent',
  DELEGATE_OTHER_PROJECT: 'Other project',
  DELEGATE_NO_SCHEMA: 'No contract',
  DELEGATION_CYCLE: 'Loop',
  DELEGATION_DEPTH: 'Too deep',
};

/** Guidance only: model turns a lead agent should allow for each agent it may call. */
export const TURNS_PER_PINNED_AGENT = 3;

/** Guidance only: extra model turns for the lead's own work (reading the task and writing its answer). */
export const LEAD_BASE_TURNS = 2;

/**
 * Suggests a floor for a lead agent's model turns.
 * @param pinCount How many agents the lead may call.
 * @returns The suggested minimum turns (3 per pinned agent plus 2), or null when there are no pins (no hint then).
 */
export function suggestedMinTurns(pinCount: number): number | null {
  return pinCount > 0 ? pinCount * TURNS_PER_PINNED_AGENT + LEAD_BASE_TURNS : null;
}

/** The chip for a refusal code this file does not know. */
export const REFUSAL_CHIP_FALLBACK = "Can't add";

/**
 * Words a refusal code as a short chip.
 * @param code The refusal code from the picker route, or null.
 * @returns The short chip, or the generic fallback for an unknown or missing code.
 */
export function refusalChip(code: string | null | undefined): string {
  return (code ? REFUSAL_CHIPS[code] : undefined) ?? REFUSAL_CHIP_FALLBACK;
}

/**
 * Lists the field names of a JSON Schema object.
 * @param schemaJson The schema as JSON text, or null.
 * @returns The property names in order; empty when the text is missing, not JSON, or has no properties.
 */
export function schemaFieldNames(schemaJson: string | null | undefined): string[] {
  if (!schemaJson) return [];
  try {
    const parsed: unknown = JSON.parse(schemaJson);
    const props = (parsed as { properties?: unknown } | null)?.properties;
    return props && typeof props === 'object' ? Object.keys(props) : [];
  } catch {
    return [];
  }
}

/**
 * Builds the read-only contract line of a pinned agent.
 * @param inputSchemaJson The callee's input schema.
 * @param outputSchemaJson The callee's output schema.
 * @returns For example "Reads invoice, vendor · returns approved, reason"; a side with no fields is left out; an empty string when neither has any.
 */
export function contractLine(inputSchemaJson: string | null | undefined, outputSchemaJson: string | null | undefined): string {
  const reads = schemaFieldNames(inputSchemaJson);
  const returns = schemaFieldNames(outputSchemaJson);
  const text = [reads.length > 0 ? `Reads ${reads.join(', ')}` : '', returns.length > 0 ? `returns ${returns.join(', ')}` : ''].filter(Boolean).join(' · ');
  return text.charAt(0).toUpperCase() + text.slice(1);
}
