/**
 * File: ApprovalResolvedList.test.tsx
 * Proves the Resolved view shows the project beside the workflow name, so same-named workflows in
 * different projects stay distinguishable.
 */
import { describe, expect, it } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { ApprovalResolvedList } from './ApprovalResolvedList';
import { pagingFrom } from '@/shared/ui/Pager';
import { makeApprovalTask } from '@/shared/test/approvalFixtures';

describe('ApprovalResolvedList', () => {
  it('shows each row\'s project beside its workflow', () => {
    const a = makeApprovalTask({ taskId: 'r-a', status: 'Resolved', projectName: 'Claims' });
    const b = makeApprovalTask({ taskId: 'r-b', status: 'Resolved', projectName: 'Underwriting' });
    render(
      <MemoryRouter>
        <ApprovalResolvedList tasks={[a, b]} paging={pagingFrom({ page: 1, pageSize: 25, totalCount: 2, setPage: () => undefined, setPageSize: () => undefined })} />
      </MemoryRouter>,
    );
    expect(within(screen.getByTestId('resolved-row-r-a')).getByTestId('workflow-project')).toHaveTextContent('Claims');
    expect(within(screen.getByTestId('resolved-row-r-b')).getByTestId('workflow-project')).toHaveTextContent('Underwriting');
  });
});
