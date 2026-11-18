// File: NodePaletteDialog.tsx
// Added 2026-11-14 (build-connector-operations-catalog). The "Add a disconnected node" dialog: the palette, with the
// Node types reference one step away. Choosing the info button on a palette node (or "Node types reference")
// swaps the dialog for the reference opened at that type, with a way back to the palette, so only one modal
// is ever open (Escape and focus keep working). The reference reads the server's node type descriptors through the
// shared client; this file owns nothing but which of the two views is showing.

import { useState } from 'react';
import { Dialog } from '../../../components/Dialog';
import { IconSparkles } from '../../../components/icons';
import { NodeTypeReference } from '../../../components/nodetypes/NodeTypeReference';
import { Button } from '../../../components/ui';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { NodePalette } from './NodePalette';

/** Props for the palette dialog. */
export interface NodePaletteDialogProps {
  readonly nodeTypes: NodeTypeRegistry;
  readonly onAddNode: (typeId: string) => void;
  readonly catalogStatus: 'loading' | 'ready' | 'error';
  readonly catalogErrorMessage?: string;
  readonly onClose: () => void;
}

/**
 * The palette dialog with the reference behind its info buttons.
 * @param props The registry, the add callback, the connector-catalog state and the close callback.
 * @returns The palette dialog, or the reference dialog while a type's information is open.
 * @remarks
 * Steps:
 * 1. Hold which type the reference is open at (`undefined` means closed; `null` means the list with no type chosen).
 * 2. While it is closed show the palette, passing it `onShowReference`.
 * 3. While it is open show the reference at that type; "Back to palette" returns, and closing ends both.
 */
export function NodePaletteDialog({ nodeTypes, onAddNode, catalogStatus, catalogErrorMessage, onClose }: NodePaletteDialogProps) {
  const [referenceFor, setReferenceFor] = useState<string | null | undefined>(undefined);

  if (referenceFor !== undefined) {
    return (
      <Dialog title="Node types" onClose={onClose} widthClass="max-w-5xl">
        <div className="mb-3">
          <Button variant="ghost" size="sm" onClick={() => setReferenceFor(undefined)}>
            Back to palette
          </Button>
        </div>
        <NodeTypeReference initialKey={referenceFor} />
      </Dialog>
    );
  }

  return (
    <Dialog title="Add a disconnected node" onClose={onClose}>
      <div className="flex items-center gap-2 mb-3 text-sm text-ink-soft">
        <IconSparkles size={14} /> Or ask the AI assistant to suggest one.
      </div>
      <NodePalette
        nodeTypes={nodeTypes}
        onAddNode={onAddNode}
        catalogStatus={catalogStatus}
        catalogErrorMessage={catalogErrorMessage}
        onShowReference={setReferenceFor}
      />
    </Dialog>
  );
}
