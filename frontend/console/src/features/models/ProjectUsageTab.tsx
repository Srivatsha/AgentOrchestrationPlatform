/**
 * File: ProjectUsageTab.tsx
 * Added 2026-11-12 (build-llm-provider-settings). The project detail page's "Usage" tab: LLM tokens and cost
 * for this project over a date range, viewed by model or by user. Gated on `usage.view`.
 */
import { useState } from 'react';
import type { UsageGroup } from '@/shared/api/IUsageClient';
import { ReadOnlyNote, Tabs } from '@/shared/ui';
import { UsageReportView } from './UsageReportView';
import { useLlmAccess } from './useLlmAccess';

/**
 * The Usage tab for one project.
 * @param props The project whose usage is shown.
 * @remarks
 * Steps:
 * 1. Without `usage.view`, show a read-only note and make no request.
 * 2. Otherwise offer "By model" and "By user" and render the report for the chosen grouping.
 */
export function ProjectUsageTab({ projectId }: { projectId: string }) {
  const { canViewUsage } = useLlmAccess();
  const [group, setGroup] = useState<UsageGroup>('model');
  if (!canViewUsage) return <ReadOnlyNote>Your personas do not allow viewing LLM usage.</ReadOnlyNote>;
  return (
    <div className="flex flex-col gap-3">
      <Tabs
        variant="section"
        label="Usage grouping"
        tabs={[
          { id: 'model', label: 'By model' },
          { id: 'user', label: 'By user' },
        ]}
        value={group}
        onChange={(id) => setGroup(id as UsageGroup)}
      />
      <UsageReportView key={group} groupBy={[group]} projectId={projectId} label={`Usage ${group === 'model' ? 'by model' : 'by user'}`} />
    </div>
  );
}
