// File: IGraphValidator.ts
// The TypeScript realization of component-technical-specification.md §2's IGraphValidator
// contract. Kept separate from IGraphSimulator (domain/simulation/) per §2's own ISP bullet: "a
// lint-only integration doesn't need to pull in simulation code."

import type { ValidationIssue, WorkflowGraph } from '../types';

/** Structural validator for the graph as a whole, run before publish. */
export interface IGraphValidator {
  validate(graph: WorkflowGraph): ValidationIssue[];
}
