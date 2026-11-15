/**
 * File: HubParts.test.tsx
 * Added 2026-11-14 (build-library-console security review). The server withholds the name of a project the caller cannot
 * reach on agent and tool reads; the project cell must then say so instead of claiming the item is tenant-wide.
 */
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { ProjectCell } from './HubParts';

describe('ProjectCell', () => {
  it('shows the project name when the server sent one', () => {
    render(<ProjectCell name="Support" projectId="p1" />);
    expect(screen.getByText('Support')).toBeInTheDocument();
  });

  it('says the item is in a project the caller is not in when the name was withheld', () => {
    render(<ProjectCell name={null} projectId="p1" />);
    expect(screen.getByText('A project you are not in')).toBeInTheDocument();
    expect(screen.queryByText('Tenant-wide')).not.toBeInTheDocument();
  });

  it('shows Tenant-wide only when there is no project at all', () => {
    render(<ProjectCell name={null} projectId={null} />);
    expect(screen.getByText('Tenant-wide')).toBeInTheDocument();
  });
});
