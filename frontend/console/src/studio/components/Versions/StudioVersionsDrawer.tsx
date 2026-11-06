// File: StudioVersionsDrawer.tsx
// The bottom drawer that hosts the "Versions" and "Promote" tabs, mounted under the canvas the same
// way WorkflowConfigDrawer is. One drawer with two tabs (rather than two drawers) because the two
// are one workflow: you look at history, then promote a version from it. The tab is controlled by
// the page so the toolbar's Versions / Promote buttons can open straight to the right one.

import { useState } from 'react';
import type { IPromotionClient } from '../../api/promotionClient';
import type { IVersionsClient, VersionDetail } from '../../api/versionsClient';
import { PromotionPanel } from './PromotionPanel';
import { VersionHistoryPanel } from './VersionHistoryPanel';

/** Which tab is showing. */
export type VersionsDrawerTab = 'versions' | 'promote';

/** Props for {@link StudioVersionsDrawer}. */
export interface StudioVersionsDrawerProps {
  readonly tab: VersionsDrawerTab;
  readonly onTabChange: (tab: VersionsDrawerTab) => void;
  readonly onClose: () => void;
  readonly versionsClient: IVersionsClient;
  readonly promotionClient: IPromotionClient;
  readonly workflowId: string;
  readonly currentUserId: string | undefined;
  readonly refreshKey: string | null;
  readonly hasUnsavedChanges: boolean;
  readonly onRestored: (detail: VersionDetail) => void;
}

/** Version history and promotion, in one tabbed drawer. */
export function StudioVersionsDrawer(props: StudioVersionsDrawerProps) {
  const { tab, onTabChange, onClose, workflowId } = props;
  const [preselectedVersionId, setPreselectedVersionId] = useState<string | null>(null);

  /** Styles a tab by whether it is selected. */
  const tabClass = (active: boolean) =>
    `px-2.5 py-1 text-xs rounded-sm border ${active ? 'border-accent text-accent' : 'border-border text-ink'} bg-surface`;

  return (
    <section className="max-h-[50%] overflow-y-auto border-t border-line bg-surface-2 p-3" aria-label="Versions and promotion" data-testid="versions-drawer">
      <div className="mb-3 flex items-center gap-2">
        <button type="button" role="tab" aria-selected={tab === 'versions'} onClick={() => onTabChange('versions')} className={tabClass(tab === 'versions')}>
          Versions
        </button>
        <button type="button" role="tab" aria-selected={tab === 'promote'} onClick={() => onTabChange('promote')} className={tabClass(tab === 'promote')}>
          Promote
        </button>
        <div className="flex-1" />
        <button type="button" onClick={onClose} aria-label="Close versions panel" className="text-xs text-ink-soft underline">
          Close
        </button>
      </div>

      {!workflowId ? (
        <p className="text-xs text-ink-muted">Open a workflow to see its versions.</p>
      ) : tab === 'versions' ? (
        <VersionHistoryPanel
          client={props.versionsClient}
          workflowId={workflowId}
          refreshKey={props.refreshKey}
          hasUnsavedChanges={props.hasUnsavedChanges}
          onRestored={props.onRestored}
          onPromote={(versionId) => {
            setPreselectedVersionId(versionId);
            onTabChange('promote');
          }}
        />
      ) : (
        <PromotionPanel
          versionsClient={props.versionsClient}
          promotionClient={props.promotionClient}
          workflowId={workflowId}
          currentUserId={props.currentUserId}
          preselectedVersionId={preselectedVersionId}
          refreshKey={props.refreshKey}
        />
      )}
    </section>
  );
}
