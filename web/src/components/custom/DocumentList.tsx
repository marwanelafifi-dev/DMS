import { useEffect, useMemo, useRef, useState } from 'react';
import * as DropdownMenu from '@radix-ui/react-dropdown-menu';
import * as Popover from '@radix-ui/react-popover';
import { ChevronLeft, ChevronRight, Copy, Download, Eye, FileEdit, FilePen, FileText, Folder as FolderIcon, FolderInput, FolderPlus, Link2, Mail, MoreVertical, Pencil, PencilLine, ShieldCheck, Trash2 } from 'lucide-react';
import type { MockLibraryDocument } from '../../fixtures/documentLibrary';
import type { RolePermissionFlags } from '../../utils/api';
import { formatDateTime } from '../../utils/formatters';
import { statusLabels, statusStyles } from '../../utils/documentStatus';
import { CompactTagList } from './CompactTagList';

const rowMenuContentClass = 'z-[95] min-w-[210px] rounded-[5px] border border-[#dbe2ec] bg-white p-1.5 shadow-lg dark:border-slate-700 dark:bg-slate-900';
const rowMenuItemClass = 'flex h-9 select-none items-center gap-2 rounded-[4px] px-2.5 text-sm text-[#34425b] outline-none data-[highlighted]:bg-[#edf2f8] data-[disabled]:cursor-not-allowed data-[disabled]:opacity-45 dark:text-slate-200 dark:data-[highlighted]:bg-slate-800';

// Excel-style "click a cell to see what got cut off" — every truncated cell in this
// table is one of these instead of a plain <span title="...">, since a hover tooltip
// disappears the moment the mouse moves and doesn't work at all on touch devices.
// Plain wrapping text — for columns like Department/Owner where the whole point is
// to always show the full value, not to truncate-then-click-to-reveal.
function WrappingCellText({ value, monospace }: { value?: string | null; monospace?: boolean }) {
  if (!value) return <span className="text-[#93a4bd]">—</span>;
  return <span className={`block whitespace-normal break-words ${monospace ? 'font-mono text-xs' : ''}`}>{value}</span>;
}

function ExpandableCellText({ value, monospace }: { value?: string | null; monospace?: boolean }) {
  const [open, setOpen] = useState(false);
  if (!value) return <span className="text-[#93a4bd]">—</span>;

  return (
    <Popover.Root open={open} onOpenChange={setOpen}>
      <Popover.Trigger asChild>
        <button
          type="button"
          onClick={(event) => event.stopPropagation()}
          className={`block w-full truncate text-left hover:underline ${monospace ? 'font-mono text-xs' : ''}`}
        >
          {value}
        </button>
      </Popover.Trigger>
      <Popover.Portal>
        <Popover.Content
          side="bottom"
          align="start"
          sideOffset={4}
          onOpenAutoFocus={(event) => event.preventDefault()}
          onClick={(event) => event.stopPropagation()}
          className={`z-[100] max-w-sm rounded-[5px] border border-[#dbe2ec] bg-white px-3 py-2 text-sm text-[#26334d] shadow-lg dark:border-slate-700 dark:bg-slate-900 dark:text-white ${monospace ? 'font-mono text-xs' : ''}`}
        >
          <p className="whitespace-pre-wrap break-words">{value}</p>
        </Popover.Content>
      </Popover.Portal>
    </Popover.Root>
  );
}

export type OptionalDocumentColumn = 'department' | 'category' | 'owner' | 'modifiedAt' | 'tags' | 'status';

export const defaultVisibleDocumentColumns: ReadonlySet<OptionalDocumentColumn> = new Set([
  'department',
  'category',
  'owner',
  'modifiedAt',
  'tags',
  'status',
]);

// A subfolder of the folder currently being browsed, rendered as a navigable row
// pinned above the file rows. Previously subfolders were only reachable from the
// left-hand tree, so opening a folder whose contents were entirely subfolders
// showed nothing but "No documents in this folder".
export interface LibraryFolderRow {
  folderId: string;
  name: string;
  isRoot: boolean;
  subfolderCount: number;
  documentCount: number;
  // Set only for cross-folder search results — the folder's own parent chain
  // (e.g. "Corporate / OLD DMS / Ossia"), so a match found somewhere other than
  // the folder currently being browsed still shows exactly where it lives.
  pathLabel?: string;
  // The folder's own metadata (see EditFolderModal) — shown in the same
  // Department/Owner/Tags columns a document row uses, instead of a
  // permanent "—" that never reflected the real value even after it was set.
  department?: string;
  ownerName?: string;
  tags?: string[];
}

export interface LibraryShortcutRow {
  shortcutId: string;
  targetType: 'folder' | 'document';
  targetId: string;
  name: string;
  description?: string | null;
}

type LibraryLinkTarget = { type: 'folder' | 'document'; id: string; name: string };

interface DocumentListProps {
  documents: MockLibraryDocument[];
  folders?: LibraryFolderRow[];
  shortcuts?: LibraryShortcutRow[];
  selectedFolderIds?: Set<string>;
  onSelectedFolderIdsChange?: (ids: Set<string>) => void;
  onFolderOpen?: (folderId: string) => void;
  onFolderAction?: (action: 'rename' | 'edit' | 'copy' | 'cut' | 'delete' | 'download' | 'permissions', folderId: string) => void;
  onCreateSubfolder?: (parentFolderId: string) => void;
  onCreateShortcut?: (target: LibraryLinkTarget) => void;
  onShareLink?: (target: LibraryLinkTarget, mode: 'copy' | 'email') => void;
  onDeleteShortcut?: (shortcutId: string) => void;
  // Per-folder, because a subfolder's overrides can differ from the folder being
  // browsed. `undefined` means "not loaded yet" and is treated as "not allowed",
  // so an action is never enabled before the server has confirmed it.
  getFolderPermissions?: (folderId: string) => RolePermissionFlags | null | undefined;
  onRequestFolderPermissions?: (folderId: string) => void;
  isLoading?: boolean;
  selectedDocumentIds?: Set<string>;
  visibleColumns?: Set<OptionalDocumentColumn>;
  onSelectedDocumentIdsChange?: (ids: Set<string>) => void;
  onDocumentClick: (docId: string) => void;
  onDownload?: (docId: string) => void;
  onDownloadForEditing?: (docId: string) => void;
  onFilePermissions?: (docId: string) => void;
  onEdit?: (docId: string) => void;
  onObsoleteRequest?: (document: MockLibraryDocument) => void;
  onDocumentAction?: (action: 'copy' | 'cut' | 'rename' | 'delete', docId: string) => void;
  canDownloadForEditing?: boolean;
  // The effective permissions for the folder currently being browsed — every
  // row here belongs to that same folder, so one fetch covers all of them.
  permissions?: RolePermissionFlags | null;
  canCreateShortcuts?: boolean;
  canShareDocumentLinks?: boolean;
  // Audit metadata appears only when the user is browsing an Evidences folder.
  showEvidenceCycle?: boolean;
  // The explicit controlled-process target appears only in an Evidences folder.
  showEvidenceTargets?: boolean;
}

type SortKey = 'fileName' | 'extension' | 'folderName' | 'department' | 'category' | 'evidenceTarget' | 'owner' | 'modifiedAt' | 'tags' | 'status';

const extensionStyles: Record<MockLibraryDocument['extension'], string> = {
  txt: 'bg-slate-100 text-slate-600',
  doc: 'bg-blue-50 text-blue-700',
  docx: 'bg-blue-50 text-blue-700',
  xlsx: 'bg-emerald-50 text-emerald-700',
  pptx: 'bg-orange-50 text-orange-700',
  pdf: 'bg-red-50 text-red-700',
  png: 'bg-violet-50 text-violet-700',
  jpg: 'bg-violet-50 text-violet-700',
  jpeg: 'bg-violet-50 text-violet-700',
  file: 'bg-slate-100 text-slate-600',
};

function SelectionCheckbox({ checked, indeterminate = false, onChange, label }: {
  checked: boolean;
  indeterminate?: boolean;
  onChange: () => void;
  label: string;
}) {
  const ref = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (ref.current) ref.current.indeterminate = indeterminate;
  }, [indeterminate]);
  return (
    <input
      ref={ref}
      type="checkbox"
      checked={checked}
      onChange={onChange}
      aria-label={label}
      className="h-4 w-4 rounded border-slate-300 accent-[#3f8bca]"
    />
  );
}

export function DocumentList({
  documents,
  folders = [],
  shortcuts = [],
  selectedFolderIds = new Set(),
  onSelectedFolderIdsChange,
  onFolderOpen,
  onFolderAction,
  onCreateSubfolder,
  onCreateShortcut,
  onShareLink,
  onDeleteShortcut,
  getFolderPermissions,
  onRequestFolderPermissions,
  isLoading = false,
  selectedDocumentIds = new Set(),
  visibleColumns = new Set(defaultVisibleDocumentColumns),
  onSelectedDocumentIdsChange,
  onDocumentClick,
  onDownload,
  onDownloadForEditing,
  onFilePermissions,
  onEdit,
  onObsoleteRequest,
  onDocumentAction,
  canDownloadForEditing = false,
  permissions,
  canCreateShortcuts = false,
  canShareDocumentLinks = false,
  showEvidenceCycle = false,
  showEvidenceTargets = false,
}: DocumentListProps) {
  const [sortBy, setSortBy] = useState<SortKey>(showEvidenceTargets ? 'evidenceTarget' : 'fileName');
  const [sortDirection, setSortDirection] = useState<'asc' | 'desc'>('asc');
  const wasShowingEvidenceTargets = useRef(showEvidenceTargets);

  // Entering an Evidences folder should immediately group each process's
  // records together. Users can still click any column to choose another sort.
  useEffect(() => {
    if (showEvidenceTargets && !wasShowingEvidenceTargets.current) {
      setSortBy('evidenceTarget');
      setSortDirection('asc');
    }
    wasShowingEvidenceTargets.current = showEvidenceTargets;
  }, [showEvidenceTargets]);

  // Display-only pagination: search/sort/selection/folder-scoping are all
  // unchanged and still operate on the full `documents` list exactly as
  // before — this only limits how many <tr> rows get drawn into the DOM at
  // once, which is what actually made a large folder feel heavy to scroll.
  const PAGE_SIZE = 50;
  const [page, setPage] = useState(1);

  const sortedDocuments = useMemo(() => [...documents].sort((a, b) => {
    const values: Record<SortKey, [string | number, string | number]> = {
      fileName: [a.fileName, b.fileName],
      extension: [a.extension, b.extension],
      folderName: [a.folderName, b.folderName],
      department: [a.department, b.department],
      category: [a.category ?? '', b.category ?? ''],
      evidenceTarget: [a.evidenceTargetFileNames?.join(' ') ?? '', b.evidenceTargetFileNames?.join(' ') ?? ''],
      owner: [a.owner.fullName, b.owner.fullName],
      modifiedAt: [new Date(a.modifiedAt).getTime(), new Date(b.modifiedAt).getTime()],
      tags: [a.tags.join(' '), b.tags.join(' ')],
      status: [a.status, b.status],
    };
    const [left, right] = values[sortBy];
    const comparison = typeof left === 'number' && typeof right === 'number'
      ? left - right
      : String(left).localeCompare(String(right));
    const tieBreaker = sortBy === 'evidenceTarget' && comparison === 0
      ? a.fileName.localeCompare(b.fileName)
      : comparison;
    return sortDirection === 'asc' ? tieBreaker : -tieBreaker;
  }), [documents, sortBy, sortDirection]);

  // Clamp against the current filtered/sorted length rather than resetting
  // via an effect — if a search or folder change shrinks the list below the
  // page you were on, this just falls back to the last valid page instead of
  // rendering a blank one, with no extra state-reset logic to get wrong.
  const totalPages = Math.max(1, Math.ceil(sortedDocuments.length / PAGE_SIZE));
  const currentPage = Math.min(page, totalPages);
  const pageStart = (currentPage - 1) * PAGE_SIZE;
  const pagedDocuments = sortedDocuments.slice(pageStart, pageStart + PAGE_SIZE);

  // Selection semantics are unchanged on purpose: "select all" still means
  // every document matching the current filter/folder, not just this page —
  // otherwise a bulk delete/move after paging through would silently miss
  // whatever wasn't on the page the user happened to be looking at.
  const selectedVisibleCount = documents.filter((document) => selectedDocumentIds.has(document.documentId)).length;
  const allVisibleSelected = documents.length > 0 && selectedVisibleCount === documents.length;

  const toggleSort = (key: SortKey) => {
    if (sortBy === key) setSortDirection((current) => current === 'asc' ? 'desc' : 'asc');
    else {
      setSortBy(key);
      setSortDirection('asc');
    }
  };

  const toggleSelected = (documentId: string) => {
    const next = new Set(selectedDocumentIds);
    if (next.has(documentId)) next.delete(documentId);
    else next.add(documentId);
    onSelectedDocumentIdsChange?.(next);
  };

  const toggleAll = () => {
    const next = new Set(selectedDocumentIds);
    documents.forEach((document) => {
      if (allVisibleSelected) next.delete(document.documentId);
      else next.add(document.documentId);
    });
    onSelectedDocumentIdsChange?.(next);
  };

  const toggleSelectedFolder = (folderId: string) => {
    const next = new Set(selectedFolderIds);
    if (next.has(folderId)) next.delete(folderId);
    else next.add(folderId);
    onSelectedFolderIdsChange?.(next);
  };

  // Folders always sort by name and always sit above the files, matching how a
  // normal file browser behaves — the column sort below applies to files only.
  const sortedFolders = useMemo(
    () => [...folders].sort((left, right) => left.name.localeCompare(right.name)),
    [folders],
  );

  const header = (label: string, key: SortKey) => (
    <button type="button" onClick={() => toggleSort(key)} className={sortBy === key ? 'text-[#283a7a] dark:text-white' : ''}>
      {label}
    </button>
  );

  // table-layout:fixed distributes width strictly by these ratios. Fixed px widths
  // would let the sum exceed the container the moment several optional columns are
  // shown at once, which forces the browser to scale every column down proportionally
  // — including the file name column straight to ~0. Weights recomputed against only
  // the currently-visible columns always sum to exactly 100%, so file name keeps a
  // guaranteed generous share no matter how many optional columns are toggled on.
  const columnWidthPercents = useMemo(() => {
    const weights: Record<string, number> = {
      checkbox: 3, documentId: 9, fileName: 17, folder: 8, actions: 9,
      department: 10, category: 9, cycle: 12, evidenceTarget: 16, owner: 10, modifiedAt: 10, tags: 11, status: 10,
    };
    const activeKeys = ['checkbox', 'documentId', 'fileName', 'folder',
      ...(['department', 'category', 'owner', 'modifiedAt', 'tags', 'status'] as const).filter((c) => visibleColumns.has(c)),
      ...(showEvidenceCycle ? ['cycle'] : []),
      ...(showEvidenceTargets ? ['evidenceTarget'] : []),
      'actions'];
    const totalWeight = activeKeys.reduce((sum, key) => sum + weights[key], 0);
    return Object.fromEntries(activeKeys.map((key) => [key, (weights[key] / totalWeight) * 100]));
  }, [visibleColumns, showEvidenceCycle, showEvidenceTargets]);

  const tableRef = useRef<HTMLTableElement>(null);
  const [columnWidths, setColumnWidths] = useState<Record<string, number> | null>(null);
  const activeColumnKeys = ['checkbox', 'documentId', 'fileName', 'folder',
    ...(visibleColumns.has('department') ? ['department'] : []),
    ...(visibleColumns.has('category') ? ['category'] : []),
    ...(showEvidenceCycle ? ['cycle'] : []), ...(showEvidenceTargets ? ['evidenceTarget'] : []),
    ...(['owner', 'modifiedAt', 'tags', 'status'] as const).filter((key) => visibleColumns.has(key)), 'actions'];
  const columnSignature = activeColumnKeys.join(',');
  useEffect(() => setColumnWidths(null), [columnSignature]);

  const columnStyle = (key: string) => ({ width: columnWidths ? `${columnWidths[key]}px` : `${columnWidthPercents[key]}%` });
  const resizeHandle = (key: string, label: string) => (
    <span role="separator" aria-label={`Resize ${label} column`} aria-orientation="vertical" tabIndex={0}
      className="absolute inset-y-0 right-0 z-10 w-2 cursor-col-resize touch-none hover:bg-blue-400/40 focus:bg-blue-400/40"
      onPointerDown={(event) => {
        event.preventDefault();
        const headers = tableRef.current?.querySelectorAll('thead th');
        if (!headers) return;
        const initial = Object.fromEntries(activeColumnKeys.map((column, index) => [column, headers[index].getBoundingClientRect().width]));
        const startX = event.clientX;
        event.currentTarget.setPointerCapture(event.pointerId);
        const target = event.currentTarget;
        const move = (moveEvent: PointerEvent) => setColumnWidths({ ...initial, [key]: Math.max(60, initial[key] + moveEvent.clientX - startX) });
        const finish = () => { target.removeEventListener('pointermove', move); target.removeEventListener('pointerup', finish); target.removeEventListener('pointercancel', finish); };
        target.addEventListener('pointermove', move);
        target.addEventListener('pointerup', finish);
        target.addEventListener('pointercancel', finish);
      }}
      onKeyDown={(event) => {
        if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
        event.preventDefault();
        const headers = tableRef.current?.querySelectorAll('thead th');
        if (!headers) return;
        const widths = Object.fromEntries(activeColumnKeys.map((column, index) => [column, headers[index].getBoundingClientRect().width]));
        widths[key] = Math.max(60, widths[key] + (event.key === 'ArrowRight' ? 20 : -20));
        setColumnWidths(widths);
      }} />
  );
  const resizableHeader = (key: string, label: string, content: React.ReactNode) => (
    <th className="relative">{content}{resizeHandle(key, label)}</th>
  );

  if (isLoading) {
    return <div className="space-y-2 p-4">{[1, 2, 3, 4].map((item) => <div key={item} className="h-14 animate-pulse rounded bg-slate-100" />)}</div>;
  }

  return (
    <div className="w-full overflow-x-auto">
      <table ref={tableRef} style={columnWidths ? { width: `${Object.values(columnWidths).reduce((sum, width) => sum + width, 0)}px` } : undefined} className="data-table library-document-table w-full min-w-[1100px] table-fixed" aria-label="Documents">
        <colgroup>
          {activeColumnKeys.map((key) => <col key={key} style={columnStyle(key)} />)}
        </colgroup>
        <thead className="sticky top-0 z-10">
          <tr>
            <th className="px-3">
              <SelectionCheckbox
                checked={allVisibleSelected}
                indeterminate={selectedVisibleCount > 0 && !allVisibleSelected}
                onChange={toggleAll}
                label="Select all visible documents"
              />
            </th>
            {resizableHeader('documentId', 'Doc ID', 'Doc ID')}
            {resizableHeader('fileName', 'File name', header('File name', 'fileName'))}
            {resizableHeader('folder', 'Folder', header('Folder', 'folderName'))}
            {visibleColumns.has('department') && resizableHeader('department', 'Department', header('Department', 'department'))}
            {visibleColumns.has('category') && resizableHeader('category', 'Category', header('Category', 'category'))}
            {showEvidenceCycle && resizableHeader('cycle', 'Cycle', 'Cycle')}
            {showEvidenceTargets && resizableHeader('evidenceTarget', 'Supports process', header('Supports process', 'evidenceTarget'))}
            {visibleColumns.has('owner') && resizableHeader('owner', 'Owner', header('Owner', 'owner'))}
            {visibleColumns.has('modifiedAt') && resizableHeader('modifiedAt', 'Modified date', header('Modified date', 'modifiedAt'))}
            {visibleColumns.has('tags') && resizableHeader('tags', 'Tags', header('Tags', 'tags'))}
            {visibleColumns.has('status') && resizableHeader('status', 'Status', header('Status', 'status'))}
            <th className="text-right">Actions</th>
          </tr>
        </thead>
        <tbody>
          {currentPage === 1 && shortcuts.map((shortcut) => {
            const isFolder = shortcut.targetType === 'folder';
            const openShortcut = () => isFolder
              ? onFolderOpen?.(shortcut.targetId)
              : onDocumentClick(shortcut.targetId);
            return (
              <tr key={`shortcut-${shortcut.shortcutId}`} className="bg-[#f5f8fd] hover:bg-[#edf3fa] dark:bg-[#111827] dark:hover:bg-slate-800">
                <td className="px-3"><span className="block h-4 w-4" aria-hidden="true" /></td>
                <td className="text-[#93a4bd]">—</td>
                <td className="min-w-0">
                  <button type="button" onClick={openShortcut} className="flex w-full min-w-0 items-center gap-2 text-left" aria-label={`Open shortcut to ${shortcut.name}`}>
                    <span className="relative flex h-8 w-8 flex-shrink-0 items-center justify-center rounded bg-[#e8f1fb] text-[#2f6f9f]">
                      {isFolder ? <FolderIcon className="h-4 w-4 fill-current" /> : <FileText className="h-4 w-4" />}
                      <Link2 className="absolute -bottom-1 -right-1 h-3.5 w-3.5 rounded bg-white p-px text-[#2f6f9f] dark:bg-slate-900" />
                    </span>
                    <span className="min-w-0">
                      <span className="block truncate text-sm font-semibold leading-5 text-[#2e4083] dark:text-slate-100" title={shortcut.name}>{shortcut.name}</span>
                      <span className="mt-0.5 block truncate text-xs text-[#52627a]">Shortcut to original {isFolder ? 'folder' : 'file'}{shortcut.description ? ` · ${shortcut.description}` : ''}</span>
                    </span>
                  </button>
                </td>
                <td className="text-[#52627a] dark:text-slate-200">Original {isFolder ? 'folder' : 'file'}</td>
                {visibleColumns.has('department') && <td className="text-[#93a4bd]">—</td>}
                {visibleColumns.has('category') && <td className="text-[#93a4bd]">—</td>}
                {showEvidenceCycle && <td className="text-[#93a4bd]">—</td>}
                {showEvidenceTargets && <td className="text-[#93a4bd]">—</td>}
                {visibleColumns.has('owner') && <td className="text-[#93a4bd]">—</td>}
                {visibleColumns.has('modifiedAt') && <td className="text-[#93a4bd]">—</td>}
                {visibleColumns.has('tags') && <td className="text-[#93a4bd]">—</td>}
                {visibleColumns.has('status') && <td><span className="inline-block rounded bg-[#e8f1fb] px-2 py-1 text-xs font-medium text-[#2f6f9f]">Shortcut</span></td>}
                <td className="text-right">
                  <div className="flex items-center justify-end gap-2">
                    <button type="button" title="Open original" onClick={openShortcut} className="inline-flex h-9 w-9 items-center justify-center rounded-[4px] bg-[#2f3e83] text-white hover:bg-[#263472] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[#3f8bca]" aria-label={`Open original ${shortcut.name}`}>
                      <Link2 className="h-4 w-4" />
                    </button>
                    {canCreateShortcuts && <button type="button" title="Remove shortcut" onClick={() => onDeleteShortcut?.(shortcut.shortcutId)} className="inline-flex h-9 w-9 items-center justify-center rounded-[4px] bg-[#f1f4f8] text-[#c73c44] hover:bg-red-50 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[#3f8bca] dark:bg-slate-800" aria-label={`Remove shortcut ${shortcut.name}`}>
                      <Trash2 className="h-4 w-4" />
                    </button>}
                  </div>
                </td>
              </tr>
            );
          })}
          {/* Only on the first page: subfolders are a navigation aid for the
              folder you're in, not part of the paginated file listing, so
              repeating them above every page of files would just be noise. */}
          {currentPage === 1 && sortedFolders.map((folder) => {
            const permissions = getFolderPermissions?.(folder.folderId);
            const canDelete = Boolean(folder.isRoot ? permissions?.deleteParentFolder : permissions?.deleteSubfolder);
            const deniedTitle = 'Your role does not have permission to do this';
            const itemSummary = [
              folder.subfolderCount > 0 ? `${folder.subfolderCount} subfolder${folder.subfolderCount === 1 ? '' : 's'}` : null,
              `${folder.documentCount} file${folder.documentCount === 1 ? '' : 's'}`,
            ].filter(Boolean).join(' · ');

            return (
              <tr key={`folder-${folder.folderId}`} className="bg-[#fbfcfe] hover:bg-[#f2f6fa] dark:bg-[#111827] dark:hover:bg-slate-800">
                <td className="px-3">
                  <SelectionCheckbox
                    checked={selectedFolderIds.has(folder.folderId)}
                    onChange={() => toggleSelectedFolder(folder.folderId)}
                    label={`Select folder ${folder.name}`}
                  />
                </td>
                <td className="text-[#93a4bd]">—</td>
                <td className="min-w-0">
                  <button
                    type="button"
                    onClick={() => onFolderOpen?.(folder.folderId)}
                    className="flex w-full min-w-0 items-center gap-2 text-left"
                    aria-label={`Open folder ${folder.name}`}
                  >
                    <span className="flex h-8 w-8 flex-shrink-0 items-center justify-center rounded bg-[#fdf3d9] text-[#c98a10]">
                      <FolderIcon className="h-4 w-4 fill-current" />
                    </span>
                    <span className="min-w-0">
                      <span className="block whitespace-normal break-words text-sm font-semibold leading-5 text-[#2e4083] dark:text-slate-100">{folder.name}</span>
                      <span className="mt-0.5 block truncate text-xs text-[#52627a]">
                        {folder.pathLabel ? `${folder.pathLabel} · ${itemSummary}` : itemSummary}
                      </span>
                    </span>
                  </button>
                </td>
                <td className="text-[#93a4bd]">—</td>
                {visibleColumns.has('department') && <td className="text-[#52627a] dark:text-slate-200"><WrappingCellText value={folder.department} /></td>}
                {visibleColumns.has('category') && <td className="text-[#93a4bd]">—</td>}
                {showEvidenceCycle && <td className="text-[#93a4bd]">—</td>}
                {showEvidenceTargets && <td className="text-[#93a4bd]">—</td>}
                {visibleColumns.has('owner') && <td className="text-[#52627a] dark:text-slate-200"><WrappingCellText value={folder.ownerName} /></td>}
                {visibleColumns.has('modifiedAt') && <td className="text-[#93a4bd]">—</td>}
                {visibleColumns.has('tags') && <td>{folder.tags && folder.tags.length > 0 ? <CompactTagList tags={folder.tags} /> : <span className="text-[#93a4bd]">—</span>}</td>}
                {visibleColumns.has('status') && <td className="text-[#93a4bd]">—</td>}
                <td className="text-right">
                  <div className="flex items-center justify-end gap-2">
                    <button
                      type="button"
                      title="Open folder"
                      onClick={() => onFolderOpen?.(folder.folderId)}
                      className="inline-flex h-9 w-9 items-center justify-center rounded-[4px] bg-[#2f3e83] text-white hover:bg-[#263472] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[#3f8bca]"
                      aria-label={`Browse ${folder.name}`}
                    >
                      <FolderIcon className="h-5 w-5" />
                    </button>
                    <DropdownMenu.Root onOpenChange={(open) => { if (open) onRequestFolderPermissions?.(folder.folderId); }}>
                      <DropdownMenu.Trigger asChild>
                        <button
                          type="button"
                          title="More actions"
                          className="inline-flex h-9 w-9 items-center justify-center rounded-[4px] bg-[#f1f4f8] text-[#52627a] hover:bg-[#e7ecf2] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[#3f8bca] dark:bg-slate-800 dark:text-slate-300 dark:hover:bg-slate-700"
                          aria-label={`More actions for folder ${folder.name}`}
                        >
                          <MoreVertical className="h-4 w-4" />
                        </button>
                      </DropdownMenu.Trigger>
                      <DropdownMenu.Portal>
                        <DropdownMenu.Content className={rowMenuContentClass} sideOffset={6} align="end">
                          <DropdownMenu.Item
                            className={rowMenuItemClass}
                            disabled={!permissions?.createSubfolder}
                            title={!permissions?.createSubfolder ? deniedTitle : undefined}
                            onSelect={() => onCreateSubfolder?.(folder.folderId)}
                          >
                            <FolderPlus className="h-4 w-4" /> New Subfolder
                          </DropdownMenu.Item>
                          <DropdownMenu.Item
                            className={rowMenuItemClass}
                            disabled={!permissions?.downloadZip}
                            title={!permissions?.downloadZip ? deniedTitle : undefined}
                            onSelect={() => onFolderAction?.('download', folder.folderId)}
                          >
                            <Download className="h-4 w-4" /> Download as ZIP
                          </DropdownMenu.Item>
                          <DropdownMenu.Separator className="my-1 h-px bg-[#e2e8f0] dark:bg-slate-800" />
                          <DropdownMenu.Item
                            className={rowMenuItemClass}
                            disabled={!canCreateShortcuts}
                            title={!canCreateShortcuts ? 'Your role does not have permission to create shortcuts' : undefined}
                            onSelect={() => onCreateShortcut?.({ type: 'folder', id: folder.folderId, name: folder.name })}
                          >
                            <Link2 className="h-4 w-4" /> Create shortcut
                          </DropdownMenu.Item>
                          <DropdownMenu.Item
                            className={rowMenuItemClass}
                            disabled={!canShareDocumentLinks}
                            title={!canShareDocumentLinks ? 'Your role does not have permission to share protected links' : undefined}
                            onSelect={() => onShareLink?.({ type: 'folder', id: folder.folderId, name: folder.name }, 'copy')}
                          >
                            <Link2 className="h-4 w-4" /> Get protected link
                          </DropdownMenu.Item>
                          <DropdownMenu.Item
                            className={rowMenuItemClass}
                            disabled={!canShareDocumentLinks}
                            title={!canShareDocumentLinks ? 'Your role does not have permission to share protected links' : undefined}
                            onSelect={() => onShareLink?.({ type: 'folder', id: folder.folderId, name: folder.name }, 'email')}
                          >
                            <Mail className="h-4 w-4" /> Share by email
                          </DropdownMenu.Item>
                          <DropdownMenu.Separator className="my-1 h-px bg-[#e2e8f0] dark:bg-slate-800" />
                          <DropdownMenu.Item
                            className={rowMenuItemClass}
                            disabled={!permissions?.updateFolder}
                            title={!permissions?.updateFolder ? deniedTitle : undefined}
                            onSelect={() => onFolderAction?.('rename', folder.folderId)}
                          >
                            <Pencil className="h-4 w-4" /> Rename
                          </DropdownMenu.Item>
                          <DropdownMenu.Item
                            className={rowMenuItemClass}
                            disabled={!permissions?.folderEdit}
                            title={!permissions?.folderEdit ? deniedTitle : undefined}
                            onSelect={() => onFolderAction?.('edit', folder.folderId)}
                          >
                            <FileEdit className="h-4 w-4" /> Edit
                          </DropdownMenu.Item>
                          <DropdownMenu.Item
                            className={rowMenuItemClass}
                            disabled={!permissions?.copy}
                            title={!permissions?.copy ? deniedTitle : undefined}
                            onSelect={() => onFolderAction?.('copy', folder.folderId)}
                          >
                            <Copy className="h-4 w-4" /> Copy
                          </DropdownMenu.Item>
                          <DropdownMenu.Item
                            className={rowMenuItemClass}
                            disabled={!permissions?.cut}
                            title={!permissions?.cut ? deniedTitle : undefined}
                            onSelect={() => onFolderAction?.('cut', folder.folderId)}
                          >
                            <FolderInput className="h-4 w-4" /> Move
                          </DropdownMenu.Item>
                          <DropdownMenu.Item
                            className={`${rowMenuItemClass} text-[#c73c44]`}
                            disabled={!canDelete}
                            title={!canDelete ? deniedTitle : undefined}
                            onSelect={() => onFolderAction?.('delete', folder.folderId)}
                          >
                            <Trash2 className="h-4 w-4" /> Delete
                          </DropdownMenu.Item>
                          <DropdownMenu.Separator className="my-1 h-px bg-[#e2e8f0] dark:bg-slate-800" />
                          <DropdownMenu.Item
                            className={rowMenuItemClass}
                            disabled={!permissions?.managePermissions}
                            title={!permissions?.managePermissions ? deniedTitle : undefined}
                            onSelect={() => onFolderAction?.('permissions', folder.folderId)}
                          >
                            <ShieldCheck className="h-4 w-4" /> Folder Permissions
                          </DropdownMenu.Item>
                        </DropdownMenu.Content>
                      </DropdownMenu.Portal>
                    </DropdownMenu.Root>
                  </div>
                </td>
              </tr>
            );
          })}
          {pagedDocuments.map((document, index) => (
            <tr key={document.documentId} className={`${index % 2 ? 'bg-[#f8fafc] dark:bg-[#111827]' : 'bg-white dark:bg-[#0f172a]'} hover:bg-[#f2f6fa] dark:hover:bg-slate-800`}>
              <td className="px-3">
                <SelectionCheckbox checked={selectedDocumentIds.has(document.documentId)} onChange={() => toggleSelected(document.documentId)} label={`Select ${document.fileName}`} />
              </td>
              <td className="text-[#52627a] dark:text-slate-200">
                <WrappingCellText value={document.originalDocumentId} monospace />
              </td>
              <td className="min-w-0">
                <button type="button" onClick={() => onDocumentClick(document.documentId)} className="flex w-full min-w-0 items-center gap-2 text-left" aria-label={`Open ${document.fileName}${document.description ? ` ${document.description}` : ''}`}>
                  <span className={`flex h-8 w-8 flex-shrink-0 items-center justify-center rounded ${extensionStyles[document.extension]}`}><FileText className="h-4 w-4" /></span>
                  <span className="min-w-0">
                    <span className="block truncate text-sm font-semibold leading-5 text-[#2e4083] dark:text-slate-100" title={document.fileName}>{document.fileName}</span>
                    <span className="mt-0.5 block truncate text-xs text-[#52627a]" title={document.description}>{document.description}</span>
                  </span>
                </button>
              </td>
              <td className="text-[#52627a] dark:text-slate-200"><WrappingCellText value={document.folderName} /></td>
              {visibleColumns.has('department') && <td className="text-[#52627a] dark:text-slate-200"><WrappingCellText value={document.department} /></td>}
              {visibleColumns.has('category') && <td className="text-[#52627a] dark:text-slate-200"><WrappingCellText value={document.category} /></td>}
              {showEvidenceCycle && <td>
                {document.evidenceCycleNames?.length ? (
                  <div className="flex flex-wrap gap-1">
                    {document.evidenceCycleNames.map((cycleName) => <span key={cycleName} className="inline-flex rounded-full bg-blue-50 px-2 py-0.5 text-[11px] font-medium text-[#1763a5] dark:bg-blue-500/15 dark:text-blue-200">{cycleName}</span>)}
                  </div>
                ) : <span className="text-[#93a4bd]">Not assigned</span>}
              </td>}
              {showEvidenceTargets && <td className="text-[#52627a] dark:text-slate-200"><WrappingCellText value={document.evidenceTargetFileNames?.join(', ')} /></td>}
              {visibleColumns.has('owner') && <td className="text-[#52627a] dark:text-slate-200"><WrappingCellText value={document.owner.fullName} /></td>}
              {visibleColumns.has('modifiedAt') && <td className="text-[11px] text-[#52627a]"><ExpandableCellText value={formatDateTime(document.modifiedAt)} /></td>}
              {visibleColumns.has('tags') && (
                <td>
                  <CompactTagList tags={document.tags} />
                </td>
              )}
              {visibleColumns.has('status') && <td><span className={`inline-block whitespace-nowrap rounded px-2 py-1 text-xs font-medium ${statusStyles[document.status]}`}>{statusLabels[document.status]}</span></td>}
              <td className="text-right">
                <div className="flex items-center justify-end gap-2">
                  <button type="button" title="Preview file" onClick={(event) => { event.stopPropagation(); onDocumentClick(document.documentId); }} className="inline-flex h-9 w-9 items-center justify-center rounded-[4px] bg-[#2f3e83] text-white hover:bg-[#263472] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[#3f8bca]" aria-label={`Preview ${document.fileName}`}>
                    <Eye className="h-5 w-5" />
                  </button>
                  <DropdownMenu.Root onOpenChange={(open) => { if (open) onRequestFolderPermissions?.(document.folderId); }}>
                    <DropdownMenu.Trigger asChild>
                      <button
                        type="button"
                        title="More actions"
                        onClick={(event) => event.stopPropagation()}
                        className="inline-flex h-9 w-9 items-center justify-center rounded-[4px] bg-[#f1f4f8] text-[#52627a] hover:bg-[#e7ecf2] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[#3f8bca] dark:bg-slate-800 dark:text-slate-300 dark:hover:bg-slate-700"
                        aria-label={`More actions for ${document.fileName}`}
                      >
                        <MoreVertical className="h-4 w-4" />
                      </button>
                    </DropdownMenu.Trigger>
                    <DropdownMenu.Portal>
                      <DropdownMenu.Content className={rowMenuContentClass} sideOffset={6} align="end" onClick={(event) => event.stopPropagation()}>
                        <DropdownMenu.Item className={rowMenuItemClass} onSelect={() => onDownload?.(document.documentId)}>
                          <Download className="h-4 w-4" /> Download
                        </DropdownMenu.Item>
                        <DropdownMenu.Item
                          className={rowMenuItemClass}
                          disabled={!canDownloadForEditing}
                          title={!canDownloadForEditing ? 'Your role does not have Download for Editing permission' : undefined}
                          onSelect={() => onDownloadForEditing?.(document.documentId)}
                        >
                          <PencilLine className="h-4 w-4" /> Download for Editing
                        </DropdownMenu.Item>
                        {document.status === 'released' && document.currentVersionId && onObsoleteRequest
                          && (document.hasPendingObsoleteRequest || (getFolderPermissions ? getFolderPermissions(document.folderId) : permissions)?.submitForApproval) && (
                          <DropdownMenu.Item className={rowMenuItemClass} disabled={document.hasPendingObsoleteRequest}
                            onSelect={() => onObsoleteRequest(document)}>
                            {document.hasPendingObsoleteRequest ? 'Obsolete Request Pending' : 'Obsolete Request'}
                          </DropdownMenu.Item>
                        )}
                        <DropdownMenu.Separator className="my-1 h-px bg-[#e2e8f0] dark:bg-slate-800" />
                        <DropdownMenu.Item
                          className={rowMenuItemClass}
                          disabled={!canCreateShortcuts}
                          title={!canCreateShortcuts ? 'Your role does not have permission to create shortcuts' : undefined}
                          onSelect={() => onCreateShortcut?.({ type: 'document', id: document.documentId, name: document.fileName })}
                        >
                          <Link2 className="h-4 w-4" /> Create shortcut
                        </DropdownMenu.Item>
                        <DropdownMenu.Item
                          className={rowMenuItemClass}
                          disabled={!canShareDocumentLinks}
                          title={!canShareDocumentLinks ? 'Your role does not have permission to share protected links' : undefined}
                          onSelect={() => onShareLink?.({ type: 'document', id: document.documentId, name: document.fileName }, 'copy')}
                        >
                          <Link2 className="h-4 w-4" /> Get protected link
                        </DropdownMenu.Item>
                        <DropdownMenu.Item
                          className={rowMenuItemClass}
                          disabled={!canShareDocumentLinks}
                          title={!canShareDocumentLinks ? 'Your role does not have permission to share protected links' : undefined}
                          onSelect={() => onShareLink?.({ type: 'document', id: document.documentId, name: document.fileName }, 'email')}
                        >
                          <Mail className="h-4 w-4" /> Share by email
                        </DropdownMenu.Item>
                        <DropdownMenu.Item
                          className={rowMenuItemClass}
                          disabled={!permissions?.edit}
                          title={!permissions?.edit ? 'Your role does not have permission to edit this' : undefined}
                          onSelect={() => onEdit?.(document.documentId)}
                        >
                          <FilePen className="h-4 w-4" /> Edit
                        </DropdownMenu.Item>
                        <DropdownMenu.Separator className="my-1 h-px bg-[#e2e8f0] dark:bg-slate-800" />
                        <DropdownMenu.Item
                          className={rowMenuItemClass}
                          disabled={!permissions?.fileCopy}
                          title={!permissions?.fileCopy ? 'Your role does not have permission to copy this' : undefined}
                          onSelect={() => onDocumentAction?.('copy', document.documentId)}
                        >
                          <Copy className="h-4 w-4" /> Copy
                        </DropdownMenu.Item>
                        <DropdownMenu.Item
                          className={rowMenuItemClass}
                          disabled={!permissions?.fileCut}
                          title={!permissions?.fileCut ? 'Your role does not have permission to move this' : undefined}
                          onSelect={() => onDocumentAction?.('cut', document.documentId)}
                        >
                          <FolderInput className="h-4 w-4" /> Move
                        </DropdownMenu.Item>
                        <DropdownMenu.Item
                          className={rowMenuItemClass}
                          disabled={!permissions?.updateFile}
                          title={!permissions?.updateFile ? 'Your role does not have permission to rename this' : undefined}
                          onSelect={() => onDocumentAction?.('rename', document.documentId)}
                        >
                          <Pencil className="h-4 w-4" /> Rename
                        </DropdownMenu.Item>
                        <DropdownMenu.Item
                          className={`${rowMenuItemClass} text-[#c73c44]`}
                          disabled={!permissions?.deleteFile}
                          title={!permissions?.deleteFile ? 'Your role does not have permission to delete this' : undefined}
                          onSelect={() => onDocumentAction?.('delete', document.documentId)}
                        >
                          <Trash2 className="h-4 w-4" /> Delete
                        </DropdownMenu.Item>
                        <DropdownMenu.Separator className="my-1 h-px bg-[#e2e8f0] dark:bg-slate-800" />
                        <DropdownMenu.Item
                          className={rowMenuItemClass}
                          disabled={!permissions?.fileManagePermissions}
                          title={!permissions?.fileManagePermissions ? 'Your role does not have permission to manage File Permissions here' : undefined}
                          onSelect={() => onFilePermissions?.(document.documentId)}
                        >
                          <ShieldCheck className="h-4 w-4" /> File Permissions
                        </DropdownMenu.Item>
                      </DropdownMenu.Content>
                    </DropdownMenu.Portal>
                  </DropdownMenu.Root>
                </div>
              </td>
            </tr>
          ))}
        </tbody>
      </table>

      <div className="flex items-center justify-between border-t border-[#e2e8f0] bg-[#f7f9fc] px-4 py-2.5 dark:border-slate-700 dark:bg-[#0b1220]">
        <p className="text-xs text-[#52627a] dark:text-slate-400">
          {sortedFolders.length > 0 && `${sortedFolders.length} folder${sortedFolders.length === 1 ? '' : 's'} · `}
          {sortedDocuments.length === 0
            ? 'No documents'
            : `Showing ${pageStart + 1}–${Math.min(pageStart + PAGE_SIZE, sortedDocuments.length)} of ${sortedDocuments.length}`}
        </p>
        <div className="flex items-center gap-2">
          <span className="text-xs text-[#52627a] dark:text-slate-400">
            Page {currentPage} of {totalPages}
          </span>
          <button
            type="button"
            onClick={() => setPage((current) => Math.max(1, current - 1))}
            disabled={currentPage <= 1}
            className="inline-flex h-8 w-8 items-center justify-center rounded-[4px] text-[#52627a] hover:bg-[#edf2f8] disabled:cursor-not-allowed disabled:opacity-40 dark:text-slate-300 dark:hover:bg-slate-800"
            aria-label="Previous page"
          >
            <ChevronLeft className="h-4 w-4" />
          </button>
          <button
            type="button"
            onClick={() => setPage((current) => Math.min(totalPages, current + 1))}
            disabled={currentPage >= totalPages}
            className="inline-flex h-8 w-8 items-center justify-center rounded-[4px] text-[#52627a] hover:bg-[#edf2f8] disabled:cursor-not-allowed disabled:opacity-40 dark:text-slate-300 dark:hover:bg-slate-800"
            aria-label="Next page"
          >
            <ChevronRight className="h-4 w-4" />
          </button>
        </div>
      </div>
    </div>
  );
}
