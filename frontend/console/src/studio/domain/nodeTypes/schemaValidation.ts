// File: schemaValidation.ts
// Shared generic-schema validation every INodeTypeDefinition's own validate() calls as step 1
// (component-technical-specification.md §2's own Steps comment: "Validate the node's properties
// against getPropertySchema()") before running its type-specific structural rule -- factored out
// of each node type file so the five node type definitions never duplicate the same
// required/enum-membership loop (DRY, and a single place to fix a schema-checking bug).

import type { GraphNode, ValidationIssue } from '../types';
import type { JsonSchema } from './INodeTypeDefinition';

/**
 * Checks a node's properties against its own JSON Schema's required/enum constraints.
 *
 * Steps:
 * 1. For every schema field marked `required`, confirm the node's properties bag carries a
 *    non-empty value for it; emit a blocking `MISSING_REQUIRED_PROPERTY` issue if not.
 * 2. For every `enum`-typed field that IS present, confirm its value is one of `enumValues`;
 *    emit a blocking `INVALID_ENUM_VALUE` issue if not (a schema with no `enumValues` populated
 *    yet -- e.g. the real connector catalog hasn't loaded -- skips this check entirely rather
 *    than rejecting every value, since an empty allow-list is "not yet known," not "nothing is
 *    valid").
 */
export function validateAgainstSchema(node: GraphNode, schema: JsonSchema, typeId: string): ValidationIssue[] {
  const issues: ValidationIssue[] = [];

  for (const [key, field] of Object.entries(schema)) {
    const value = node.properties[key];

    // Typed as string, but a graph can arrive from outside; a stray number must be a validation issue, not a crash.
    if (field.required && (typeof value !== 'string' || value.trim() === '')) {
      issues.push({
        severity: 'blocking',
        code: 'MISSING_REQUIRED_PROPERTY',
        message: `${typeId} node "${node.nodeId}" is missing required property "${field.title}".`,
        nodeId: node.nodeId,
      });
      continue;
    }

    if (field.type === 'enum' && value !== undefined && field.enumValues && field.enumValues.length > 0) {
      if (!field.enumValues.includes(value)) {
        issues.push({
          severity: 'blocking',
          code: 'INVALID_ENUM_VALUE',
          message: `${typeId} node "${node.nodeId}" property "${field.title}" value "${value}" is not one of: ${field.enumValues.join(', ')}.`,
          nodeId: node.nodeId,
        });
      }
    }
  }

  return issues;
}
