/**
 * File: WorkflowNameWithProject.test.tsx
 * Proves the shared name-plus-project display: the project shows beside the name when known, shows
 * nothing extra when unknown, can be hidden on single-project pages, and the plain-text option label
 * follows the same rule. Also covers the approval inbox rows, where the same workflow name in two
 * projects must stay distinguishable.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { WorkflowNameWithProject, workflowOptionLabel } from './WorkflowNameWithProject';
import { ApprovalTaskList } from '@/features/approvals/ApprovalTaskList';
import { pagingFrom } from './Pager';
import { makeApprovalTask } from '@/shared/test/approvalFixtures';

describe('WorkflowNameWithProject', () => {
  it('shows the project beside the name', () => {
    render(<WorkflowNameWithProject name="Claims intake" projectName="Claims" />);
    expect(screen.getByText('Claims intake')).toBeInTheDocument();
    expect(screen.getByTestId('workflow-project')).toHaveTextContent('Claims');
  });

  it('renders nothing extra when the project name is missing, and never invents one', () => {
    render(<WorkflowNameWithProject name="Claims intake" projectName={null} />);
    expect(screen.queryByTestId('workflow-project')).toBeNull();
  });

  it('can hide the project on a page already filtered to one project', () => {
    render(<WorkflowNameWithProject name="Claims intake" projectName="Claims" hideProject />);
    expect(screen.queryByTestId('workflow-project')).toBeNull();
  });

  it('builds a plain option label', () => {
    expect(workflowOptionLabel('Intake', 'Claims')).toBe('Intake (Claims)');
    expect(workflowOptionLabel('Intake', null)).toBe('Intake');
  });
});

describe('ApprovalTaskList project display', () => {
  it('tells apart two tasks whose workflows share a name', () => {
    const tasks = [
      makeApprovalTask({ taskId: 't1', workflowName: 'Intake', projectName: 'Claims' }),
      makeApprovalTask({ taskId: 't2', workflowName: 'Intake', projectName: 'Underwriting' }),
      makeApprovalTask({ taskId: 't3', workflowName: 'Intake', projectName: null }),
    ];
    render(
      <MemoryRouter>
        <ApprovalTaskList tasks={tasks} paging={pagingFrom({ page: 1, pageSize: 25, totalCount: 3, setPage: () => undefined, setPageSize: () => undefined })} outcomes={{}} onResolve={vi.fn()} />
      </MemoryRouter>,
    );
    expect(within(screen.getByTestId('approval-row-t1')).getByTestId('workflow-project')).toHaveTextContent('Claims');
    expect(within(screen.getByTestId('approval-row-t2')).getByTestId('workflow-project')).toHaveTextContent('Underwriting');
    expect(within(screen.getByTestId('approval-row-t3')).queryByTestId('workflow-project')).toBeNull();
  });
});
