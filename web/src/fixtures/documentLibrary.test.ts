import { describe, expect, it } from 'vitest';
import {
  createUnavailableLibraryDocument,
  mockLibraryDocuments,
  mockLibraryFolders,
  requiredLibraryExtensions,
  resolveLibraryStatus,
} from './documentLibrary';

describe('document library mock data', () => {
  it('keeps a missing live owner distinct from the uploader and fixture owners', () => {
    const fixture = mockLibraryDocuments[0];
    const liveDocument = createUnavailableLibraryDocument({
      ...fixture, owner: undefined, ownerId: 'live-owner', uploadedByUser: undefined,
    }, 'Preview unavailable');

    expect(liveDocument.owner).toEqual({ userId: 'live-owner', fullName: 'Unknown owner' });
  });

  it('shows the VP approval stage and preserves correction status', () => {
    const document = { ...mockLibraryDocuments[0], status: 'pending_approval' as const, approvalStage: 'vp_approval' as const };
    expect(resolveLibraryStatus(document)).toBe('vp_approval');
    expect(resolveLibraryStatus({ ...document, approvalStatus: 'correction_requested' })).toBe('correction_in_progress');
  });
  it('contains Folder 1 and Folder 2', () => {
    expect(mockLibraryFolders.map((folder) => folder.name)).toEqual(['Folder 1', 'Folder 2']);
  });

  it.each([
    ['folder-1', 'Folder 1'],
    ['folder-2', 'Folder 2'],
  ])('contains every required file type in %s', (folderId, folderName) => {
    const extensions = mockLibraryDocuments
      .filter((document) => document.folderId === folderId)
      .map((document) => document.extension)
      .sort();

    expect(extensions).toEqual([...requiredLibraryExtensions].sort());
    expect(mockLibraryDocuments.filter((document) => document.folderName === folderName)).toHaveLength(7);
  });

  it('provides the required searchable metadata for every document', () => {
    mockLibraryDocuments.forEach((document) => {
      expect(document.department).toBeTruthy();
      expect(document.owner.fullName).toBeTruthy();
      expect(document.createdAt).toMatch(/^\d{4}-\d{2}-\d{2}T/);
      expect(document.modifiedAt).toMatch(/^\d{4}-\d{2}-\d{2}T/);
      expect(Array.isArray(document.tags)).toBe(true);
    });
  });
});
