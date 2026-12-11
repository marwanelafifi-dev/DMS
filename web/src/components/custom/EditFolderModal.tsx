import { useEffect, useState, type ReactNode } from 'react';
import { Button } from '../ui';
import { X, AlertCircle } from 'lucide-react';
import { apiClient } from '../../utils/api';
import { ModalOverlay } from '../ui/ModalOverlay';
import { TagSelector } from './TagSelector';

const inputClass = 'w-full rounded border border-gray-300 px-3 py-2 text-sm dark:border-slate-600 dark:bg-slate-800 dark:text-white';

interface EditFolderModalProps {
  folderId: string;
  folderName: string;
  initialDescription?: string;
  initialDepartment?: string;
  initialTags?: string[];
  initialOwnerId?: string;
  onClose: () => void;
  onSaved: () => void;
}

// The folder's own metadata (Description/Department/Tags/Owner), distinct
// from renaming — gated on the separate "Edit" (FolderEdit) permission
// rather than "Rename".
export function EditFolderModal({
  folderId, folderName, initialDescription, initialDepartment, initialTags, initialOwnerId,
  onClose, onSaved,
}: EditFolderModalProps) {
  const [description, setDescription] = useState(initialDescription ?? '');
  const [department, setDepartment] = useState(initialDepartment ?? '');
  const [tags, setTags] = useState<string[]>(initialTags ?? []);
  const [ownerId, setOwnerId] = useState(initialOwnerId ?? '');
  const [canChangeOwner, setCanChangeOwner] = useState(false);
  const [canManageAssignments, setCanManageAssignments] = useState(false);
  const [managerIds, setManagerIds] = useState<string[]>([]);
  const [managerSearch, setManagerSearch] = useState('');
  const [vpIds, setVpIds] = useState<string[]>([]);
  const [vpSearch, setVpSearch] = useState('');
  const [folderLoaded, setFolderLoaded] = useState(false);
  const [isLoading, setIsLoading] = useState(true);
  const [isSaving, setIsSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [users, setUsers] = useState<Array<{ userId: string; fullName: string; role?: string | null; isActive?: boolean }>>([]);
  const [departmentOptions, setDepartmentOptions] = useState<string[]>([]);

  const eligibleManagers = users
    .filter((u) => u.isActive !== false && (u.userId === ownerId || u.role === 'Manager' || u.role === 'Full Access'))
    .sort((a, b) => {
      const selectedDifference = Number(managerIds.includes(b.userId)) - Number(managerIds.includes(a.userId));
      return selectedDifference || a.fullName.localeCompare(b.fullName);
    });
  const selectedManagers = users.filter((u) => managerIds.includes(u.userId));
  const eligibleVps = users
    .filter((u) => vpIds.includes(u.userId) || (u.isActive !== false && u.role?.trim().toLowerCase() === 'vp'))
    .filter((u) => u.fullName.toLowerCase().includes(vpSearch.trim().toLowerCase()))
    .sort((a, b) => Number(vpIds.includes(b.userId)) - Number(vpIds.includes(a.userId)) || a.fullName.localeCompare(b.fullName));

  useEffect(() => {
    let cancelled = false;
    (async () => {
      setIsLoading(true);
      try {
        const [usersRes, departmentRes, folderRes, permissionsRes] = await Promise.all([
          apiClient.getUsers({ activeOnly: false }),
          apiClient.getDropdownList('department'),
          apiClient.getFolder(folderId),
          apiClient.getMyEffectivePermissions(folderId),
        ]);
        if (cancelled) return;
        setUsers(usersRes.data || []);
        setDepartmentOptions((departmentRes.data || []).map((i: { label: string }) => i.label));
        setManagerIds(folderRes.data?.managerIds || []);
        setVpIds(folderRes.data?.vpIds || []);
        setFolderLoaded(true);
        setCanChangeOwner(permissionsRes.data?.canChangeFolderOwner === true);
        setCanManageAssignments(permissionsRes.data?.managePermissions === true);
      } catch {
        setError('Could not load folder settings. Close this window and try again.');
        // Non-fatal — Department/Owner dropdowns just stay empty; Description/
        // Tags don't depend on either fetch.
      } finally {
        if (!cancelled) setIsLoading(false);
      }
    })();
    return () => { cancelled = true; };
  }, [folderId]);

  const handleSave = async () => {
    setIsSaving(true);
    setError(null);
    try {
      const res = await apiClient.updateFolderMetadata(folderId, {
        description,
        department,
        tags,
        ownerId: canChangeOwner ? ownerId || undefined : undefined,
        managerIds,
        vpIds,
      });
      if (!res.success) throw new Error(res.error);
      onSaved();
      onClose();
    } catch (err: any) {
      setError(err?.response?.data?.error || err.message || 'Failed to save changes');
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <ModalOverlay onClose={onClose} className="fixed inset-0 z-[80] flex items-center justify-center bg-black/50 p-4">
      <div className="flex max-h-[90vh] w-full max-w-lg flex-col overflow-hidden rounded-lg bg-white shadow-xl dark:bg-slate-900">
        <div className="flex items-center justify-between border-b border-gray-200 px-6 py-4 dark:border-slate-700">
          <div className="min-w-0">
            <h2 className="text-lg font-semibold text-navy-900 dark:text-white">Edit Folder</h2>
            <p className="truncate text-sm text-gray-500 dark:text-slate-400">{folderName}</p>
          </div>
          <button onClick={onClose} className="flex-shrink-0 text-gray-500 hover:text-gray-700 dark:text-slate-400" aria-label="Close">
            <X className="h-5 w-5" />
          </button>
        </div>

        <div className="flex-1 overflow-y-auto px-6 py-5 space-y-4">
          {error && (
            <div className="flex gap-2 rounded border border-red-200 bg-red-50 p-3 text-sm text-red-700 dark:border-red-900 dark:bg-red-900/20 dark:text-red-300">
              <AlertCircle className="h-4 w-4 flex-shrink-0" /> {error}
            </div>
          )}
          <Field label="Description">
            <textarea value={description} onChange={(e) => setDescription(e.target.value)} rows={3} className={inputClass} placeholder="What this folder is for…" />
          </Field>
          <Field label="Tags">
            <TagSelector value={tags} onChange={setTags} />
          </Field>
          <Field label="Department">
            <select value={department} onChange={(e) => setDepartment(e.target.value)} className={inputClass} disabled={isLoading}>
              <option value="">Select…</option>
              {departmentOptions.map((d) => <option key={d} value={d}>{d}</option>)}
            </select>
          </Field>
          <Field label="Owner">
            <select value={ownerId} onChange={(e) => setOwnerId(e.target.value)} className={inputClass} disabled={isLoading || !canChangeOwner}>
              <option value="">Select…</option>
              {users.filter((u) => u.isActive !== false || u.userId === ownerId).map((u) => <option key={u.userId} value={u.userId}>{u.fullName}</option>)}
            </select>
            {!canChangeOwner && (
              <p className="mt-1 text-xs text-gray-500 dark:text-slate-400">Only a Full Access administrator can change the folder owner.</p>
            )}
          </Field>
          <Field label="Manager(s)">
            <fieldset disabled={!canManageAssignments || isSaving} className="rounded border border-gray-300 p-2 disabled:opacity-70 dark:border-slate-600">
              {selectedManagers.length > 0 && (
                <div className="mb-2 rounded-md border border-blue-200 bg-blue-50 p-2 dark:border-blue-900 dark:bg-blue-900/20">
                  <p className="mb-1.5 text-xs font-medium text-blue-900 dark:text-blue-200">Selected ({selectedManagers.length})</p>
                  <div className="flex flex-wrap gap-1.5">
                    {selectedManagers.map((manager) => (
                      <span key={manager.userId} className="inline-flex items-center gap-1 rounded-full bg-white px-2 py-1 text-xs text-navy-900 shadow-sm dark:bg-slate-800 dark:text-white">
                        {manager.fullName}
                        <button
                          type="button"
                          onClick={() => setManagerIds((current) => current.filter((id) => id !== manager.userId))}
                          className="rounded-full text-gray-400 hover:text-red-600 dark:hover:text-red-400"
                          aria-label={`Remove ${manager.fullName}`}
                        >
                          <X className="h-3.5 w-3.5" />
                        </button>
                      </span>
                    ))}
                  </div>
                </div>
              )}
              <input
                value={managerSearch}
                onChange={(e) => setManagerSearch(e.target.value)}
                className={inputClass}
                placeholder="Search managers…"
              />
              <div className="mt-2 max-h-40 space-y-1 overflow-y-auto">
                {eligibleManagers
                  .filter((u) => u.fullName.toLowerCase().includes(managerSearch.trim().toLowerCase()))
                  .map((u) => (
                    <label key={u.userId} className="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 text-sm hover:bg-slate-50 dark:text-slate-200 dark:hover:bg-white/5">
                      <input
                        type="checkbox"
                        checked={managerIds.includes(u.userId)}
                        onChange={(e) => setManagerIds((current) => e.target.checked
                          ? [...current, u.userId]
                          : current.filter((id) => id !== u.userId))}
                      />
                      {u.fullName}
                    </label>
                  ))}
              </div>
              <p className="mt-2 text-xs text-gray-500 dark:text-slate-400">Assigned managers can view, download, upload, update and delete files, and edit folder metadata. Deleting or moving the folder and managing permissions require stronger access. The folder owner can also be selected as a manager.</p>
            </fieldset>
            {!canManageAssignments && <p className="mt-1 text-xs text-gray-500">Changing reviewer assignments requires permission to manage this folder's permissions.</p>}
          </Field>
          <Field label="VP reviewer(s)">
            <fieldset disabled={!canManageAssignments || isSaving} className="rounded border border-gray-300 p-2 disabled:opacity-70 dark:border-slate-600">
              <p className="mb-2 text-xs text-gray-600 dark:text-slate-300">Select active users with the VP role. Assigned VPs automatically receive folder administrator access to this folder and its files. Their role also needs Document Workflow, VP Approval and Approve permissions.</p>
              <input value={vpSearch} onChange={(e) => setVpSearch(e.target.value)} className={inputClass} placeholder="Search VP reviewers..." aria-label="Search VP reviewers" />
              <div className="mt-2 max-h-40 space-y-1 overflow-y-auto">
                {eligibleVps.map((u) => (
                    <label key={u.userId} className="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 text-sm hover:bg-slate-50 dark:text-slate-200 dark:hover:bg-white/5">
                      <input type="checkbox" checked={vpIds.includes(u.userId)} onChange={(e) => setVpIds((current) => e.target.checked ? [...current, u.userId] : current.filter((id) => id !== u.userId))} />
                      {u.fullName}{u.role ? ` (${u.role})` : ''}{u.isActive === false ? ' — inactive' : ''}{u.role?.trim().toLowerCase() !== 'vp' ? ' — existing assignment' : ''}
                    </label>
                  ))}
                {eligibleVps.length === 0 && <p className="px-2 py-2 text-xs text-gray-500">No matching VP users. Assign the VP role to an active user first.</p>}
              </div>
              <p className="mt-2 text-xs text-gray-500 dark:text-slate-400">{vpIds.length} selected. Assignments apply to this folder only.</p>
            </fieldset>
          </Field>
        </div>

        <div className="flex gap-3 border-t border-gray-200 px-6 py-4 dark:border-slate-700">
          <Button onClick={handleSave} disabled={isSaving || isLoading || !folderLoaded} className="flex-1">{isSaving ? 'Saving…' : 'Save Changes'}</Button>
          <Button onClick={onClose} disabled={isSaving} variant="secondary" className="flex-1">Cancel</Button>
        </div>
      </div>
    </ModalOverlay>
  );
}

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div>
      <label className="mb-1 block text-sm font-medium text-navy-900 dark:text-white">{label}</label>
      {children}
    </div>
  );
}
