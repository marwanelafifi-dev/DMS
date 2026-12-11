import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { BulkOperationsModal } from './BulkOperationsModal';

describe('controlled workflow bulk actions', () => {
  it('keeps direct approval and rejection unavailable while retaining download and delete', () => {
    render(<BulkOperationsModal selectedDocuments={[]} onClose={vi.fn()} onSuccess={vi.fn()} />);
    expect(screen.getByRole('button', { name: /Approve All/i })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Reject All/i })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Download All/i })).toBeEnabled();
    expect(screen.getByRole('button', { name: /Delete All/i })).toBeEnabled();
    expect(screen.getByText(/Approve or request corrections for each document in Document Workflow/)).toBeInTheDocument();
  });
});
