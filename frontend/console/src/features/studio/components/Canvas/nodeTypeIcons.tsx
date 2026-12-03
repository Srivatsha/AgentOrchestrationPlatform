/**
 * File: nodeTypeIcons.tsx
 * Added 2026-11-24 (build-console-polish part 3, step 2). The ONE presentation map from a Studio node type id to its line icon,
 * used by the palette list, the add-next menu and every canvas node. Icons come from the Console's own set (`@/shared/ui/icons`);
 * nothing here defines a node type, so Studio keeps matching the server's node type catalog exactly (a test checks that every
 * type in the catalog fixture has an entry here). A type with no entry falls back to the neutral step glyph, so a new type never
 * renders without an icon. Icons are decorative (`aria-hidden`): the step's name is always shown beside them.
 */
import type { ComponentType, SVGProps } from 'react';
import {
  IconAgent,
  IconApproval,
  IconChat,
  IconClock,
  IconDecision,
  IconFork,
  IconGlobe,
  IconJoin,
  IconMail,
  IconLoop,
  IconQueues,
  IconSend,
  IconStep,
  IconSubWorkflow,
  IconTable,
  IconTerminal,
  IconTransform,
  IconWrench,
} from '@/shared/ui/icons';

/** Props every step icon accepts. */
type StepIconProps = SVGProps<SVGSVGElement> & { size?: number };

/** Node type id to icon. Keep in step with the catalog; the parity test in nodeTypeIcons.test.tsx fails when a type is missing. */
export const NODE_TYPE_ICONS: Readonly<Record<string, ComponentType<StepIconProps>>> = {
  'toolkit.http': IconGlobe,
  'harness.turn': IconChat,
  'agent.invoke': IconAgent,
  'tool.run': IconWrench,
  'file.read_table': IconTable,
  'email.send': IconMail,
  'queue.add_item': IconQueues,
  'queue.read_items': IconQueues,
  'notify.webhook': IconSend,
  decision: IconDecision,
  'agent.router': IconDecision,
  'approval.human': IconApproval,
  'wait.timer': IconClock,
  'parallel.fork': IconFork,
  'parallel.join': IconJoin,
  'loop.foreach': IconLoop,
  'workflow.call': IconSubWorkflow,
  'transform.set': IconTransform,
  'data.transform': IconTransform,
  'transform.calculate': IconTransform,
  terminal: IconTerminal,
};

/**
 * One step icon.
 * @param props.typeId The node type id; an unknown id shows the neutral step glyph.
 * @param props.size Pixel size; defaults to 16 (sized to body text).
 * @param props.rest Any other SVG attribute (className, x, y for use inside the canvas SVG).
 * @returns A decorative `<svg>`.
 */
export function NodeTypeIcon({ typeId, size = 16, ...rest }: { typeId: string; size?: number } & SVGProps<SVGSVGElement>) {
  const Glyph = NODE_TYPE_ICONS[typeId] ?? IconStep;
  return <Glyph size={size} {...rest} />;
}
