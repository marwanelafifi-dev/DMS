import { useEffect, useMemo, useState } from 'react';
import * as Dialog from '@radix-ui/react-dialog';
import { preventModalOutsideDismiss } from '../ui/ModalOverlay';
import * as DropdownMenu from '@radix-ui/react-dropdown-menu';
import { Check, ChevronDown, Columns3, Copy, FolderInput, MoreVertical, Pencil, Search, Trash2, X } from 'lucide-react';
import type { Folder } from '../../types';
import { Button } from '../ui';
import type { OptionalDocumentColumn } from './DocumentList';
import { useToast } from '../../hooks/useToast';
import { folderPathLabel } from '../../utils/folderPath';

const columnOptions: Array<{ id: OptionalDocumentColumn; label: string }> = [
  { id: 'department', label: 'Department' },
  { id: 'category', label: 'Category' },
  { id: 'owner', label: 'Owner' },
  { id: 'modifiedAt', label: 'Modified date' },
  { id: 'tags', label: 'Tags' },
  { id: 'status', label: 'Status' },
];

const menuContentClass = 'z-[95] min-w-[190px] rounded-[5px] border border-[#dbe2ec] bg-white p-1.5 shadow-lg dark:border-slate-700 dark:bg-slate-900';
const menuItemClass = 'flex h-9 select-none items-center gap-2 rounded-[4px] px-2.5 text-sm text-[#34425b] outline-none data-[highlighted]:bg-[#edf2f8] data-[disabled]:cursor-not-allowed data-[disabled]:opacity-45 dark:text-slate-200 dark:data-[highlighted]:bg-slate-800';

export function ColumnVisibilityMenu({ visibleColumns, onChange }: {
  visibleColumns: Set<OptionalDocumentColumn>;
  onChange: (columns: Set<OptionalDocumentColumn>) => void;
}) {
  const toggleColumn = (column: OptionalDocumentColumn) => {
    const next = new Set(visibleColumns);
    if (next.has(column)) next.delete(column);
    else next.add(column);
    onChange(next);
  };

  return (
    <DropdownMenu.Root>
      <DropdownMenu.Trigger asChild>
        <button className="ml-auto inline-flex h-9 items-center gap-2 rounded-[4px] px-2 text-sm text-[#64748b] hover:bg-[#edf2f8] hover:text-[#283a7a] dark:text-slate-200 dark:hover:bg-slate-800 dark:hover:text-white" type="button" aria-label="Columns">
          <Columns3 className="h-4 w-4" /> Columns
        </button>
      </DropdownMenu.Trigger>
      <DropdownMenu.Portal>
        <DropdownMenu.Content className={menuContentClass} sideOffset={6} align="end">
          <DropdownMenu.Label className="px-2.5 py-1.5 text-xs font-semibold uppercase tracking-wide text-[#718198]">Visible columns</DropdownMenu.Label>
          {columnOptions.map((column) => (
            <DropdownMenu.CheckboxItem
              key={column.id}
              checked={visibleColumns.has(column.id)}
              onCheckedChange={() => toggleColumn(column.id)}
              className={menuItemClass}
            >
              <span className="flex h-4 w-4 items-center justify-center"><DropdownMenu.ItemIndicator><Check className="h-3.5 w-3.5" /></DropdownMenu.ItemIndicator></span>
              {column.label}
            </DropdownMenu.CheckboxItem>
          ))}
        </DropdownMenu.Content>
      </DropdownMenu.Portal>
    </DropdownMenu.Root>
  );
}

// Multi-select tag filter — scoped by the caller to whatever set of documents is
// currently in view (e.g. just the folder being browsed), with its own small
// search box for finding one tag among many, kept separate from the main
// document-search box (which searches file name/owner/etc., not just tags).
export function TagFilterMenu({ availableTags, selectedTags, onChange }: {
  availableTags: string[];
  selectedTags: string[];
  onChange: (tags: string[]) => void;
}) {
  const [search, setSearch] = useState('');
  const filteredTags = useMemo(
    () => availableTags.filter((tag) => tag.toLowerCase().includes(search.trim().toLowerCase())),
    [availableTags, search],
  );

  const toggleTag = (tag: string) => {
    onChange(selectedTags.includes(tag) ? selectedTags.filter((t) => t !== tag) : [...selectedTags, tag]);
  };

  const label = selectedTags.length === 0
    ? 'All tags'
    : selectedTags.length === 1
      ? selectedTags[0]
      : `${selectedTags.length} tags selected`;

  return (
    <DropdownMenu.Root onOpenChange={(open) => { if (!open) setSearch(''); }}>
      <DropdownMenu.Trigger asChild>
        <button
          type="button"
          disabled={availableTags.length === 0}
          title={availableTags.length === 0 ? 'No tags on any document here' : 'Filter by tag'}
          aria-label="Filter documents by tag"
          className="field-control flex h-9 w-full items-center justify-between gap-2 text-left sm:w-[170px] disabled:cursor-not-allowed disabled:opacity-50"
        >
          <span className="truncate">{label}</span>
          <ChevronDown className="h-4 w-4 flex-shrink-0 text-[#8494ac]" />
        </button>
      </DropdownMenu.Trigger>
      <DropdownMenu.Portal>
        <DropdownMenu.Content className={`${menuContentClass} max-h-72 min-w-[220px] overflow-y-auto`} sideOffset={6} align="start">
          <div className="sticky top-0 z-10 bg-white pb-1.5 dark:bg-slate-900">
            <input
              type="text"
              value={search}
              onChange={(event) => setSearch(event.target.value)}
              onKeyDown={(event) => event.stopPropagation()}
              placeholder="Search tags..."
              aria-label="Search tags"
              autoFocus
              className="field-control h-8 w-full text-sm"
            />
          </div>
          {selectedTags.length > 0 && (
            <DropdownMenu.Item
              className={`${menuItemClass} text-[#3f8bca]`}
              onSelect={(event) => { event.preventDefault(); onChange([]); }}
            >
              <X className="h-3.5 w-3.5" /> Clear selection
            </DropdownMenu.Item>
          )}
          {filteredTags.length === 0 ? (
            <p className="px-2.5 py-2 text-xs text-[#94a3b8]">No matching tags</p>
          ) : (
            filteredTags.map((tag) => (
              <DropdownMenu.CheckboxItem
                key={tag}
                checked={selectedTags.includes(tag)}
                onCheckedChange={() => toggleTag(tag)}
                onSelect={(event) => event.preventDefault()}
                className={menuItemClass}
              >
                <span className="flex h-4 w-4 items-center justify-center"><DropdownMenu.ItemIndicator><Check className="h-3.5 w-3.5" /></DropdownMenu.ItemIndicator></span>
                <span className="truncate">{tag}</span>
              </DropdownMenu.CheckboxItem>
            ))
          )}
        </DropdownMenu.Content>
      </DropdownMenu.Portal>
    </DropdownMenu.Root>
  );
}

export type LibraryBulkAction = 'copy' | 'delete' | 'move' | 'rename';

interface LibraryBulkActionsProps {
  selectedCount: number;
  selectedNames: string[];
  canRename: boolean;
  canDelete?: boolean;
  renameCurrentName?: string;
  renameIsFile?: boolean;
  folders: Folder[];
  disabledDestinationIds?: Set<string>;
  containsNonEmptyFolder?: boolean;
  requestedAction?: LibraryBulkAction | null;
  onRequestedActionHandled?: () => void;
  onRequestedActionDismissed?: () => void;
  onConfirm: (action: LibraryBulkAction, value?: string) => Promise<string | undefined> | string | undefined;
}

function fileExtension(name: string) {
  const match = name.match(/(\.[^./\\]+)$/);
  return match?.[1].toLowerCase() ?? '';
}

export function LibraryBulkActions({
  selectedCount,
  selectedNames,
  canRename,
  canDelete = true,
  renameCurrentName,
  renameIsFile = false,
  folders,
  disabledDestinationIds = new Set(),
  containsNonEmptyFolder = false,
  requestedAction = null,
  onRequestedActionHandled,
  onRequestedActionDismissed,
  onConfirm,
}: LibraryBulkActionsProps) {
  const [action, setAction] = useState<LibraryBulkAction | null>(null);
  const [value, setValue] = useState('');
  const [error, setError] = useState('');
  const [extensionConfirmed, setExtensionConfirmed] = useState(false);
  const [isRequestedAction, setIsRequestedAction] = useState(false);
  const [isConfirming, setIsConfirming] = useState(false);
  const [destinationSearch, setDestinationSearch] = useState('');
  const { showError } = useToast();

  // A requested action can arrive from outside this menu (e.g. the folder
  // tree's own "Delete"/"Rename" context-menu item), which never passed
  // through the disabled dropdown item above — so the permission check has
  // to be re-applied here too, or a Deny override/role could be silently
  // bypassed just by triggering the action from a different entry point.
  useEffect(() => {
    if (!requestedAction || selectedCount === 0) return;
    if (requestedAction === 'delete' && !canDelete) {
      showError('You do not have permission to delete this.');
      onRequestedActionHandled?.();
      onRequestedActionDismissed?.();
      return;
    }
    if (requestedAction === 'rename' && !canRename) {
      showError('You do not have permission to rename this.');
      onRequestedActionHandled?.();
      onRequestedActionDismissed?.();
      return;
    }
    setIsRequestedAction(true);
    setAction(requestedAction);
    onRequestedActionHandled?.();
  }, [canDelete, canRename, onRequestedActionDismissed, onRequestedActionHandled, requestedAction, selectedCount, showError]);

  useEffect(() => {
    if (action === 'rename') setValue(renameCurrentName ?? '');
    else setValue('');
    setError('');
    setExtensionConfirmed(false);
    setDestinationSearch('');
  }, [action, renameCurrentName]);

  const availableDestinations = useMemo(
    () => folders.filter((folder) => !disabledDestinationIds.has(folder.folderId)),
    [disabledDestinationIds, folders],
  );
  const destinationOptions = useMemo(
    () => availableDestinations
      .map((folder) => ({
        folder,
        path: folderPathLabel(folder.folderId, folders) || folder.name,
      }))
      .sort((left, right) => left.path.localeCompare(right.path)),
    [availableDestinations, folders],
  );
  const matchingDestinations = useMemo(() => {
    const term = destinationSearch.trim().toLocaleLowerCase();
    if (!term) return destinationOptions.slice(0, 12);
    return destinationOptions.filter(({ folder, path }) => `${folder.name} ${path}`.toLocaleLowerCase().includes(term)).slice(0, 80);
  }, [destinationOptions, destinationSearch]);
  const selectedDestination = destinationOptions.find(({ folder }) => folder.folderId === value);

  if (selectedCount === 0) return null;

  const confirm = async () => {
    if ((action === 'copy' || action === 'move') && !value) {
      setError('Choose a destination folder.');
      return;
    }
    if (action === 'rename') {
      if (!value.trim()) {
        setError('Name is required.');
        return;
      }
      const changedExtension = renameIsFile && fileExtension(value) !== fileExtension(renameCurrentName ?? '');
      if (changedExtension && !extensionConfirmed) {
        setError('Changing the file extension can make the file unreadable. Confirm once more to continue.');
        setExtensionConfirmed(true);
        return;
      }
    }
    if (action === 'delete' && value.trim() !== 'DELETE') {
      setError('Type DELETE exactly to confirm.');
      return;
    }
    if (!action) return;
    setIsConfirming(true);
    try {
      const operationError = await onConfirm(action, value.trim() || undefined);
      if (operationError) {
        setError(operationError);
        return;
      }
      setIsRequestedAction(false);
      setAction(null);
    } finally {
      setIsConfirming(false);
    }
  };

  const actionTitle = action ? `${action[0].toUpperCase()}${action.slice(1)} selected ${selectedCount === 1 ? 'item' : 'items'}` : '';

  return (
    <div className="flex items-center gap-2">
      <span className="whitespace-nowrap text-xs font-medium text-[#52627a] dark:text-slate-200">{selectedCount} {selectedCount === 1 ? 'item' : 'items'} selected</span>
      <DropdownMenu.Root>
        <DropdownMenu.Trigger asChild>
          <button type="button" aria-label="Actions for selected items" title="Actions for selected items" className="inline-flex h-9 w-9 items-center justify-center rounded-[4px] border border-[#cbd5e3] bg-white text-[#52627a] hover:bg-[#edf2f8] dark:border-slate-700 dark:bg-slate-900 dark:text-slate-200">
            <MoreVertical className="h-4 w-4" />
          </button>
        </DropdownMenu.Trigger>
        <DropdownMenu.Portal>
          <DropdownMenu.Content className={menuContentClass} sideOffset={6} align="end">
            <DropdownMenu.Item className={menuItemClass} onSelect={() => setAction('copy')}><Copy className="h-4 w-4" /> Copy</DropdownMenu.Item>
            <DropdownMenu.Item
              className={`${menuItemClass} text-[#c73c44]`}
              disabled={!canDelete}
              aria-label="Delete"
              title={!canDelete ? 'Your role does not have permission to delete this' : undefined}
              onSelect={() => setAction('delete')}
            >
              <Trash2 className="h-4 w-4" /> Delete
            </DropdownMenu.Item>
            <DropdownMenu.Item className={menuItemClass} onSelect={() => setAction('move')}><FolderInput className="h-4 w-4" /> Move</DropdownMenu.Item>
            <DropdownMenu.Item
              className={menuItemClass}
              disabled={!canRename}
              aria-label="Rename"
              aria-describedby={!canRename ? 'rename-selection-help' : undefined}
              title={!canRename ? 'Only one item can be renamed at a time' : undefined}
              onSelect={() => setAction('rename')}
            >
              <Pencil className="h-4 w-4" /> Rename
            </DropdownMenu.Item>
            {!canRename && <span id="rename-selection-help" className="sr-only">Only one item can be renamed at a time.</span>}
          </DropdownMenu.Content>
        </DropdownMenu.Portal>
      </DropdownMenu.Root>

      <Dialog.Root open={action !== null} onOpenChange={(open) => {
        if (open) return;
        setAction(null);
        if (isRequestedAction) onRequestedActionDismissed?.();
        setIsRequestedAction(false);
      }}>
        <Dialog.Portal>
          <Dialog.Overlay className="fixed inset-0 z-[100] bg-slate-950/50" />
          <Dialog.Content onPointerDownOutside={preventModalOutsideDismiss} onInteractOutside={preventModalOutsideDismiss} className={`fixed left-1/2 top-1/2 z-[101] max-h-[calc(100dvh-2rem)] w-[calc(100%-2rem)] -translate-x-1/2 -translate-y-1/2 overflow-y-auto rounded-[5px] border border-[#dbe2ec] bg-white shadow-xl dark:border-slate-700 dark:bg-slate-900 ${action === 'copy' || action === 'move' ? 'max-w-lg' : 'max-w-md'}`}>
            <div className="flex items-center justify-between border-b border-[#e2e8f0] px-5 py-4 dark:border-white/10">
              <Dialog.Title className="section-heading">{actionTitle}</Dialog.Title>
              <Dialog.Close asChild><button type="button" aria-label="Close bulk action dialog" className="text-[#718198] hover:text-[#26334d]"><X className="h-5 w-5" /></button></Dialog.Close>
            </div>
            <Dialog.Description className="sr-only">Configure and confirm the selected library operation.</Dialog.Description>
            <div className="space-y-4 p-5">
              {(action === 'copy' || action === 'move') && (
                <label className="block text-sm font-medium text-[#34425b] dark:text-slate-100">
                  Destination folder
                  <div className="mt-2 overflow-hidden rounded-[5px] border border-[#cbd5e3] bg-white dark:border-slate-700 dark:bg-slate-950">
                    <div className="flex items-center gap-2 border-b border-[#e2e8f0] px-3 dark:border-white/10">
                      <Search className="h-4 w-4 shrink-0 text-[#718198]" aria-hidden="true" />
                      <input
                        autoFocus
                        type="search"
                        role="combobox"
                        aria-label="Search destination folders"
                        aria-controls="destination-folder-results"
                        aria-expanded="true"
                        aria-invalid={Boolean(error)}
                        aria-describedby={error ? 'bulk-action-error' : undefined}
                        value={destinationSearch}
                        onChange={(event) => { setDestinationSearch(event.target.value); setError(''); }}
                        placeholder="Search by folder name or full path"
                        className="h-10 w-full bg-transparent text-sm text-[#26334d] outline-none placeholder:text-[#718198] dark:text-white"
                      />
                    </div>
                    {selectedDestination && (
                      <div className="flex items-start justify-between gap-3 border-b border-[#e2e8f0] bg-[#f7f9fc] px-3 py-2 text-xs dark:border-white/10 dark:bg-slate-900">
                        <span className="min-w-0 whitespace-normal break-words text-[#52627a] dark:text-slate-200">Selected: <span className="font-medium text-[#26334d] dark:text-white">{selectedDestination.path}</span></span>
                        <button type="button" onClick={() => setValue('')} className="shrink-0 font-medium text-[#1763a5] hover:underline">Clear</button>
                      </div>
                    )}
                    <div id="destination-folder-results" role="listbox" aria-label="Destination folders" className="max-h-52 overflow-y-auto py-1">
                      {matchingDestinations.length > 0 ? matchingDestinations.map(({ folder, path }) => (
                        <button
                          type="button"
                          role="option"
                          aria-selected={folder.folderId === value}
                          key={folder.folderId}
                          onClick={() => { setValue(folder.folderId); setDestinationSearch(''); setError(''); }}
                          className={`flex w-full items-start gap-2 px-3 py-2 text-left text-sm outline-none hover:bg-[#edf2f8] focus-visible:bg-[#edf2f8] dark:hover:bg-slate-800 dark:focus-visible:bg-slate-800 ${folder.folderId === value ? 'bg-[#edf4fb] font-medium text-[#1763a5] dark:bg-slate-800' : 'text-[#52627a] dark:text-slate-200'}`}
                        >
                          <FolderInput className="mt-0.5 h-4 w-4 shrink-0 text-[#718198]" aria-hidden="true" />
                          <span className="min-w-0 flex-1 whitespace-normal break-words">{path}</span>
                          {folder.folderId === value && <Check className="mt-0.5 h-4 w-4 shrink-0" aria-label="Selected" />}
                        </button>
                      )) : (
                        <p className="px-3 py-3 text-sm text-[#718198]">No folders match that name or path.</p>
                      )}
                    </div>
                    {!destinationSearch && destinationOptions.length > matchingDestinations.length && (
                      <p className="border-t border-[#e2e8f0] px-3 py-2 text-xs text-[#718198] dark:border-white/10">Showing the first {matchingDestinations.length} folders. Search to find another destination.</p>
                    )}
                  </div>
                </label>
              )}
              {action === 'delete' && (
                <div className="space-y-3">
                  {containsNonEmptyFolder && <p className="text-sm font-medium text-[#b96a08]">Warning: the selection contains a non-empty folder and all of its documents will be deleted.</p>}
                  <ul className="max-h-28 space-y-1 overflow-y-auto text-sm text-[#52627a]">{selectedNames.slice(0, 5).map((name) => <li key={name}>• {name}</li>)}</ul>
                  <label className="block text-sm font-medium text-[#34425b] dark:text-slate-100">
                    Type <span className="font-mono font-bold text-[#c73c44]">DELETE</span> to confirm
                    <input autoFocus className="field-control mt-2 w-full font-mono" value={value} placeholder="DELETE" onChange={(event) => { setValue(event.target.value); setError(''); }} />
                  </label>
                </div>
              )}
              {action === 'rename' && (
                <label className="block text-sm font-medium text-[#34425b] dark:text-slate-100">
                  New name
                  <input autoFocus className="field-control mt-2 w-full" value={value} aria-invalid={Boolean(error)} aria-describedby={error ? 'bulk-action-error' : undefined} onChange={(event) => { setValue(event.target.value); setError(''); setExtensionConfirmed(false); }} />
                </label>
              )}
              {error && <p id="bulk-action-error" role="alert" className="text-sm text-[#c73c44]">{error}</p>}
              <div className="flex justify-end gap-2">
                <Dialog.Close asChild><Button variant="secondary" type="button" disabled={isConfirming}>Cancel</Button></Dialog.Close>
                <Button variant={action === 'delete' ? 'danger' : 'primary'} type="button" onClick={confirm} disabled={isConfirming || (action === 'delete' && value.trim() !== 'DELETE')}>
                  {isConfirming ? 'Working…' : action === 'rename' && extensionConfirmed ? 'Change extension' : action === 'copy' ? 'Copy items' : action === 'move' ? 'Move items' : action === 'delete' ? 'Delete items' : 'Rename item'}
                </Button>
              </div>
            </div>
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>
    </div>
  );
}
