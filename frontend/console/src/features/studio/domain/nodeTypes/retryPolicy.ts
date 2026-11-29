// File: retryPolicy.ts
// The optional per-node retry/timeout policy every ACTION node type (toolkit.http, harness.turn,
// notify.webhook) exposes. The three keys and their ranges mirror the Agent Runner's
// NodeExecutionPolicy exactly (src/AgentRunner/AgentPlatform.AgentRunner.Application/Models/NodeExecutionPolicy.cs):
// MaxAttempts 1..10, BackoffSeconds 0..3600 (doubles on each retry), TimeoutSeconds 0..86400 per
// attempt (0 = none). Kept in one file so the three action node types share one definition and the
// runner/Studio ranges cannot drift apart in three places.

import type { GraphNode, ValidationIssue } from '../types';
import type { JsonSchema } from './INodeTypeDefinition';

/** Ranges kept in lockstep with NodeExecutionPolicy.cs. */
export const RETRY_POLICY_LIMITS = {
  MaxAttempts: { min: 1, max: 10 },
  BackoffSeconds: { min: 0, max: 3600 },
  TimeoutSeconds: { min: 0, max: 86400 },
} as const;

/** The schema fragment spread into each action node type's own schema. All fields optional. */
export const RETRY_POLICY_SCHEMA: JsonSchema = {
  MaxAttempts: {
    type: 'number',
    title: 'Max attempts (optional)',
    role: 'config',
    description: 'Total tries including the first (1-10). Leave empty for no retry. A failed attempt is retried after a durable-timer backoff; configuration errors are never retried.',
  },
  BackoffSeconds: {
    type: 'number',
    title: 'Retry backoff seconds (optional)',
    role: 'config',
    description: 'Delay before the first retry (0-3600); doubles on each further retry. Defaults to 5 when Max attempts > 1.',
  },
  TimeoutSeconds: {
    type: 'number',
    title: 'Timeout seconds (optional)',
    role: 'config',
    description: 'Per-attempt time limit (1-86400). When it expires the attempt fails and the node follows its failure route; the underlying call cannot be cancelled and may still complete. Leave empty for no limit.',
  },
};

/**
 * Checks the three policy keys on one node.
 *
 * Steps:
 * 1. For each key that is present and non-blank, require an integer inside its range
 *    (a typo'd retry count would otherwise silently mean "never retry").
 * 2. Emit one blocking RETRY_POLICY_INVALID issue per bad key.
 */
export function validateRetryPolicy(node: GraphNode, typeId: string): ValidationIssue[] {
  const issues: ValidationIssue[] = [];

  for (const [key, limit] of Object.entries(RETRY_POLICY_LIMITS)) {
    const raw = node.properties[key];
    if (raw === undefined || raw.trim() === '') {
      continue;
    }
    const value = Number(raw);
    if (!Number.isInteger(value) || value < limit.min || value > limit.max) {
      issues.push({
        severity: 'blocking',
        code: 'RETRY_POLICY_INVALID',
        message: `${typeId} node "${node.nodeId}" property "${key}" must be a whole number between ${limit.min} and ${limit.max}, but is "${raw}".`,
        nodeId: node.nodeId,
      });
    }
  }

  return issues;
}

/**
 * The optional "Continue if this step fails" property the action node types expose (build-run-failure-status).
 * Matches the server descriptor's ContinueOnFailure exactly: enum "true"/"false", default "false", not required, config,
 * not bindable. Stored as the string the Runner reads; the property panel renders it as a checkbox (format 'checkbox').
 */
export const CONTINUE_ON_FAILURE_SCHEMA: JsonSchema = {
  ContinueOnFailure: {
    type: 'enum',
    title: 'Continue if this step fails',
    role: 'config',
    default: 'false',
    enumValues: ['true', 'false'],
    format: 'checkbox',
    description: 'If this step fails, the run carries on along its Always path instead of stopping.',
  },
};
