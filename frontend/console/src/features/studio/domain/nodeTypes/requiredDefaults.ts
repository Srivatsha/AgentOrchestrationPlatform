// File: requiredDefaults.ts
// The starting properties of a newly added node: every REQUIRED property that declares a default gets that default
// (decision Operator "Equals", approval AssigneeRule "role:Approver" and SlaWindowMinutes "1440", wait.timer
// Duration "5"), so the node is valid as soon as it is added and what the editor shows is what is saved. The
// values equal what the Agent Runner applies when the property is absent (see the server node type descriptors).
// Optional properties are left empty on purpose: an empty optional field means "use the Runner's default".

import type { INodeTypeDefinition } from './INodeTypeDefinition';

/**
 * Builds the initial properties bag for a new node of one type.
 * @param definition The node type definition, or undefined for an unknown type.
 * @returns A fresh object holding each required property's default; empty when there are none.
 * @remarks Steps: read the type's property schema; keep the entries that are required and have a default; return them as a key/value object.
 */
export function requiredDefaults(definition: INodeTypeDefinition | undefined): Record<string, string> {
  const out: Record<string, string> = {};
  if (!definition) return out;
  for (const [key, field] of Object.entries(definition.getPropertySchema())) {
    if (field.required && field.default !== undefined) out[key] = field.default;
  }
  return out;
}
