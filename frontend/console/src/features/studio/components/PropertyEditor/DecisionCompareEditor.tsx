// File: DecisionCompareEditor.tsx
// The "compare with" part of a Decision's settings, added 2026-11-30 (build-calculate-step): the person chooses "A fixed value" (the existing Expected value box, unchanged) or
// "Another value from the run" (exactly one binding, picked with the same binding picker as everywhere else, for example a value a Calculate step produced). When the second is
// chosen the stored CompareWithBinding replaces ExpectedValue at run time (if both are set, CompareWithBinding wins and ExpectedValue is ignored, and the panel says so); a decision that never sets it behaves exactly as before. The choice itself is derived from the stored
// properties (a non-blank CompareWithBinding means "another value"), so nothing extra is saved. Pure display plus two property writes; the rules live in decisionNodeType.ts.

import { useState, type ChangeEvent } from 'react';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { AgentContracts } from '../../domain/dataMapping/agentContracts';
import { isSingleReference } from '../../domain/dataMapping/bindingSyntax';
import { COMPARE_WITH_KEY } from '../../domain/nodeTypes/decisionNodeType';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { BindingPicker } from './BindingPicker';

/** Props for the compare-with editor. */
export interface DecisionCompareEditorProps {
  readonly node: GraphNode;
  readonly onPropertyChange: (key: string, value: string) => void;
  readonly graph?: WorkflowGraph;
  readonly registry?: NodeTypeRegistry;
  readonly assets?: readonly AssetSummary[];
  readonly contracts?: AgentContracts;
}

const inputClass = 'border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink';

/**
 * The compare-with chooser of a Decision.
 * @param props The node, the change callback and the data-flow context for the binding picker.
 * @returns The fieldset with the two choices and the matching input.
 * @remarks Steps: start in "another value" mode when the node already has a CompareWithBinding; choosing "A fixed value" clears the binding (so the fixed value is used again); choosing "Another value from the run" keeps the fixed value stored but unused; the binding box warns when it is not exactly one {{binding}}.
 */
export function DecisionCompareEditor({ node, onPropertyChange, graph, registry, assets, contracts }: DecisionCompareEditorProps) {
  const compareWith = node.properties[COMPARE_WITH_KEY] ?? '';
  const expected = node.properties['ExpectedValue'] ?? '';
  const [otherChosen, setOtherChosen] = useState(compareWith.trim() !== '');
  const other = otherChosen || compareWith.trim() !== '';
  const fixedId = `prop-${node.nodeId}-ExpectedValue`;
  const bindingId = `prop-${node.nodeId}-${COMPARE_WITH_KEY}`;
  const groupName = `compare-${node.nodeId}`;
  const shapeProblem = compareWith.trim() !== '' && !isSingleReference(compareWith.trim());

  return (
    <fieldset className="flex flex-col gap-2" data-testid="decision-compare-with">
      <legend className="text-xs text-ink-soft">Compare with</legend>
      <div className="flex flex-col gap-1">
        <label className="flex items-center gap-2 text-sm text-ink">
          <input type="radio" name={groupName} checked={!other} onChange={() => { setOtherChosen(false); if (compareWith !== '') onPropertyChange(COMPARE_WITH_KEY, ''); }} />
          A fixed value
        </label>
        <label className="flex items-center gap-2 text-sm text-ink">
          <input type="radio" name={groupName} checked={other} onChange={() => setOtherChosen(true)} />
          Another value from the run
        </label>
      </div>

      {!other && (
        <div className="flex flex-col gap-1">
          <label htmlFor={fixedId} className="text-xs text-ink-soft">
            Expected value
            <span className="text-danger"> *</span>
          </label>
          <input id={fixedId} type="text" value={expected} className={inputClass} onChange={(e: ChangeEvent<HTMLInputElement>) => onPropertyChange('ExpectedValue', e.target.value)} />
        </div>
      )}

      {other && (
        <div className="flex flex-col gap-1">
          <label htmlFor={bindingId} className="text-xs text-ink-soft">
            Value from the run
            <span className="text-danger"> *</span>
          </label>
          <input id={bindingId} type="text" value={compareWith} spellCheck={false} placeholder="{{nodes.calc.output.tolerance}}" className={`${inputClass} font-mono`} onChange={(e: ChangeEvent<HTMLInputElement>) => onPropertyChange(COMPARE_WITH_KEY, e.target.value)} />
          {graph && registry && (
            <BindingPicker graph={graph} registry={registry} nodeId={node.nodeId} assets={assets} contracts={contracts} describedBy={bindingId} buttonLabel="Insert value from a step" onInsert={(text) => onPropertyChange(COMPARE_WITH_KEY, text)} />
          )}
          {shapeProblem && (
            <p className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid="decision-compare-with-problem">
              Use exactly one value from the run, with no other text, for example {'{{nodes.calc.output.tolerance}}'}.
            </p>
          )}
          <p className="text-xs text-ink-muted" data-testid="decision-compare-with-replaces">
            A value from the run replaces the fixed expected value: when both are set, only the value from the run is used.
            {expected.trim() !== '' && ' A fixed expected value is still stored on this step and is ignored.'}
          </p>
          <p className="text-xs text-ink-muted">Numbers are compared as numbers (12.50 equals 12.5), text ignores upper and lower case, dates are compared by day and time. Two values that cannot be compared fail the step with a plain reason.</p>
        </div>
      )}
    </fieldset>
  );
}
