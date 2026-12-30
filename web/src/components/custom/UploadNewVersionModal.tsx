import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Button } from '../ui';
import { X, AlertCircle, FileText } from 'lucide-react';
import { apiClient } from '../../utils/api';
import { ModalOverlay } from '../ui/ModalOverlay';
import { doclingApi } from '../../services/doclingApi';
import { releasesWithoutApproval } from '../../utils/directDocumentRelease';

const inputClass = 'w-full rounded border border-gray-300 px-3 py-2 text-sm dark:border-slate-600 dark:bg-slate-800 dark:text-white';

function splitFileName(name: string): { base: string; ext: string } {
  const dotIndex = name.lastIndexOf('.');
  if (dotIndex <= 0) return { base: name, ext: '' };
  return { base: name.slice(0, dotIndex), ext: name.slice(dotIndex) };
}

interface UploadNewVersionModalProps {
  pcarId?: string;
  documentId: string;
  file: File;
  onClose: () => void;
  onUploaded: () => void;
  workflowMode?: 'choose' | 'correction';
}

interface VersionReview {
  approvalId?: string;
  status: 'pending' | 'correction_requested';
  isObsoleteRequest?: boolean;
}

function readVersionReview(doc: {
  versionReview?: VersionReview | null; approvalStatus?: string; approvalId?: string;
  hasPendingObsoleteRequest?: boolean; status?: string;
}): VersionReview | null {
  if (doc.versionReview !== undefined) return doc.versionReview;
  const status = doc.approvalStatus ?? (doc.status === 'pending_approval' ? 'pending' : null);
  return status === 'pending' || status === 'correction_requested'
    ? { status, approvalId: doc.approvalId, isObsoleteRequest: doc.hasPendingObsoleteRequest }
    : null;
}

// Uploading a new version was previously a single silent action (pick a
// file, it uploads immediately) — no chance to set a version label or touch
// the document's metadata. This collects both before the upload happens.
export function UploadNewVersionModal({ documentId, file, onClose, onUploaded, pcarId, workflowMode = 'choose' }: UploadNewVersionModalProps) {
  const [isLoading, setIsLoading] = useState(true);
  const [savingAction, setSavingAction] = useState<'draft' | 'submit' | 'release' | null>(null);
  const [error, setError] = useState<string | null>(null);

  const [description, setDescription] = useState('');
  const [tags, setTags] = useState<string[]>([]);
  const [customTags, setCustomTags] = useState('');
  const [versionLabel, setVersionLabel] = useState('');
  const { ext: fileExtension } = splitFileName(file.name);
  const [fileNameBase, setFileNameBase] = useState(() => splitFileName(file.name).base);
  const [currentVersionDisplay, setCurrentVersionDisplay] = useState<string | null>(null);
  const [category, setCategory] = useState('');
  const [savedCategory, setSavedCategory] = useState('');
  const [documentOrigin, setDocumentOrigin] = useState('Internal');
  const [isEvidence, setIsEvidence] = useState(false);
  const [evidenceCycles, setEvidenceCycles] = useState<any[]>([]);
  const [auditCycleId, setAuditCycleId] = useState('');
  const [department, setDepartment] = useState('');
  const [ownerId, setOwnerId] = useState('');
  const [users, setUsers] = useState<Array<{ userId: string; fullName: string; isActive?: boolean }>>([]);
  const [canChangeOwner, setCanChangeOwner] = useState(false);
  const [canSubmitForApproval, setCanSubmitForApproval] = useState(false);
  const [review, setReview] = useState<VersionReview | null>(null);
  const [checkingReview, setCheckingReview] = useState(false);
  const [reviewFeedback, setReviewFeedback] = useState('');
  const awaitingReview = review?.status === 'pending';
  const hasActiveWorkflow = review !== null;
  const [approvalNotes, setApprovalNotes] = useState('');
  const [uploadedVersionId, setUploadedVersionId] = useState<string | null>(null);
  const [metadataSaved, setMetadataSaved] = useState(false);
  const uploadNotifiedRef = useRef(false);
  const versionPersistedRef = useRef(false);
  const [categoryOptions, setCategoryOptions] = useState<string[]>([]);
  const [departmentOptions, setDepartmentOptions] = useState<string[]>([]);
  const [tagOptions, setTagOptions] = useState<string[]>([]);

  useEffect(() => {
    let cancelled = false;
    (async () => {
      setIsLoading(true);
      setError(null);
      try {
        const [docRes, categoryRes, departmentRes, tagRes, usersRes, cycleRes] = await Promise.all([
          apiClient.getDocument(documentId),
          apiClient.getDropdownList('category'),
          apiClient.getDropdownList('department'),
          apiClient.getDropdownList('tag'),
          apiClient.getUsers(),
          apiClient.getAuditCycles(),
        ]);
        if (cancelled) return;
        if (!docRes.success) throw new Error(docRes.error);
        const doc = docRes.data;
        setDescription(doc.description || '');
        setCategory(doc.category || '');
        setSavedCategory(doc.category || '');
        setDocumentOrigin(doc.documentOrigin || 'Internal');
        const isEvidenceDocument = doc.isOperationalEvidence ?? (String(doc.category || '').toLowerCase() === 'evidence');
        setIsEvidence(isEvidenceDocument);
        if (isEvidenceDocument) {
          const matchingCycles = (cycleRes.data || []).filter((cycle: any) => cycle.standard === doc.evidenceStandard && cycle.status !== 'completed');
          setEvidenceCycles(matchingCycles);
          setAuditCycleId(matchingCycles.find((cycle: any) => cycle.status === 'active')?.auditCycleId ?? matchingCycles[0]?.auditCycleId ?? '');
        } else {
          setEvidenceCycles([]);
          setAuditCycleId('');
        }
        setDepartment(doc.department || '');
        setOwnerId(doc.ownerId || '');
        setReview(readVersionReview(doc));
        setUsers((usersRes.data || []).filter((user: { isActive?: boolean }) => user.isActive !== false));
        if (doc.folderId) {
          const permissionsRes = await apiClient.getMyEffectivePermissions(doc.folderId, documentId);
          if (!cancelled) {
            setCanChangeOwner(permissionsRes.data?.canChangeDocumentOwner === true);
            setCanSubmitForApproval(permissionsRes.data?.submitForApproval === true);
          }
        }
        const versions: Array<{ versionId: string; versionNumber: string; versionLabel?: string | null }> = doc.versions || doc.Versions || [];
        const currentVersion = versions.find((v) => v.versionId === doc.currentVersionId);
        if (currentVersion) {
          setCurrentVersionDisplay(currentVersion.versionLabel ? `v${currentVersion.versionNumber} — ${currentVersion.versionLabel}` : `v${currentVersion.versionNumber}`);
        }
        setCategoryOptions([...new Set<string>([...(categoryRes.data || []).map((i: { label: string }) => i.label), ...(doc.category ? [doc.category] : [])])]);
        setDepartmentOptions((departmentRes.data || []).map((i: { label: string }) => i.label));
        const fetchedTagOptions: string[] = (tagRes.data || []).map((i: { label: string }) => i.label);
        setTagOptions(fetchedTagOptions);

        // Pre-select whichever of the document's existing tags are known
        // presets — any that aren't (custom, ad-hoc tags) go into the "Other"
        // free-text field instead of being silently dropped, so the user can
        // add new tags or remove old ones without losing what's already there.
        const existingTags: string[] = doc.tags || [];
        const knownExisting = existingTags.filter((t) => fetchedTagOptions.includes(t));
        const unknownExisting = existingTags.filter((t) => !fetchedTagOptions.includes(t));
        setTags(unknownExisting.length > 0 ? [...knownExisting, 'OTHER'] : knownExisting);
        if (unknownExisting.length > 0) setCustomTags(unknownExisting.join(', '));
      } catch (err: any) {
        if (!cancelled) setError(err?.response?.data?.error || err.message || 'Failed to load document');
      } finally {
        if (!cancelled) setIsLoading(false);
      }
    })();
    return () => { cancelled = true; };
  }, [documentId]);

  const isOtherTag = tags.includes('OTHER');
  const toggleTag = (value: string) => {
    setTags((current) => (current.includes(value) ? current.filter((t) => t !== value) : [...current, value]));
  };
  const tagList = [
    ...tags.filter((t) => t !== 'OTHER'),
    ...(isOtherTag ? customTags.split(',').map((t) => t.trim()).filter(Boolean) : []),
  ];

  const isFormValid = Boolean(
    fileNameBase.trim()
    && (isEvidence ? auditCycleId : (versionLabel.trim() && description.trim() && category && department && ownerId)),
  );

  const exemptFromDocId = releasesWithoutApproval(category, documentOrigin);
  const releaseDirectly = exemptFromDocId && !hasActiveWorkflow && workflowMode !== 'correction';

  const handleUpload = async (action: 'draft' | 'submit' | 'release') => {
    if (awaitingReview) return;
    if (!isFormValid) {
      setError('Please fill in every field before uploading.');
      return;
    }
    setSavingAction(action);
    setError(null);
    let activeStep = 'Uploading the updated file';
    try {
      let versionId = uploadedVersionId;
      if (!versionId) {
        const finalFileName = `${fileNameBase.trim()}${fileExtension}`;
        const fileToUpload = finalFileName === file.name ? file : new File([file], finalFileName, { type: file.type });
        const uploadRes = await apiClient.uploadDocument(
          documentId, fileToUpload, isEvidence ? undefined : versionLabel, isEvidence ? undefined : ownerId,
          isEvidence ? auditCycleId : undefined, ...(pcarId ? [!isEvidence && category !== savedCategory ? category : undefined, pcarId] as const : !isEvidence && category !== savedCategory ? [category] as const : [] as const),
        );
        if (!uploadRes.success) throw new Error(uploadRes.error);
        versionId = uploadRes.data?.versionId;
        if (!versionId) throw new Error('The server did not return the new version ID');
        setUploadedVersionId(versionId);
        versionPersistedRef.current = true;

        // Controlled-document updates receive the same automatic Doc ID scan as brand-new
        // documents. A parser outage is non-fatal, but once parsing succeeds
        // an API rejection is shown clearly instead of silently leaving the
        // user looking at the old ID with no explanation.
        if (!exemptFromDocId) {
          let parsedContent: string | null = null;
          try {
            activeStep = 'Reading the Document ID from the updated file';
            const { extractOfficeDocumentText } = await import('../../utils/officeParser');
            parsedContent = await extractOfficeDocumentText(fileToUpload, finalFileName);

            // PDF, legacy Office, and malformed modern Office files still use
            // Docling as the compatibility fallback. Normal DOCX/PPTX/XLSX files
            // are read locally, avoiding a second multi-megabyte network upload
            // and server-side LibreOffice conversion before submission.
            if (!parsedContent) {
              const parsedDocument = await doclingApi.convertDocument(fileToUpload);
              parsedContent = parsedDocument.content;
            }
          } catch {
            // QA can still manually correct the ID or generate a new one.
          }
          if (parsedContent) {
            activeStep = 'Applying the Document ID from the updated file';
            const extractionRes = await apiClient.extractDocId(documentId, parsedContent, true);
            if (!extractionRes.success) throw new Error(extractionRes.error || 'Failed to apply the Document ID detected in the updated file');
          }
        }
      }

      if (!isEvidence && !metadataSaved) {
        activeStep = 'Saving the document metadata';
        const updateRes = await apiClient.updateDocument(documentId, { description, tags: tagList, category, department });
        if (!updateRes.success) throw new Error(updateRes.error);
        setMetadataSaved(true);
      }

      if (action === 'submit' && !releaseDirectly) {
        activeStep = 'Submitting the document for QA approval';
        const submitRes = await apiClient.submitDocumentsForApproval(
          [documentId],
          category,
          approvalNotes.trim() || undefined,
        );
        if (!submitRes.success) throw new Error(submitRes.error);
      }

      if (action === 'submit' || !uploadNotifiedRef.current) {
        uploadNotifiedRef.current = true;
        onUploaded();
      }

      onClose();
    } catch (err: any) {
      const blockingReview = err?.response?.data?.versionReview;
      if (!versionPersistedRef.current && err?.response?.status === 409 && blockingReview?.status === 'pending') {
        setReview(blockingReview);
        return;
      }
      const message = err?.response?.data?.error || err.message || 'Failed to upload the new version';
      const stepMessage = `${activeStep} failed: ${message}`;
      if (versionPersistedRef.current && !uploadNotifiedRef.current) {
        uploadNotifiedRef.current = true;
        onUploaded();
      }
      setError(versionPersistedRef.current
        ? `The new version was uploaded, but the next action failed. ${stepMessage}`
        : stepMessage);
    } finally {
      setSavingAction(null);
    }
  };

  const showWorkflowChoices = !isEvidence && !releaseDirectly && workflowMode === 'choose' && !hasActiveWorkflow;
  const formLocked = Boolean(uploadedVersionId);

  const checkReview = async () => {
    setCheckingReview(true);
    setReviewFeedback('');
    try {
      const result = await apiClient.getDocument(documentId);
      if (!result.success) throw new Error();
      const latest = readVersionReview(result.data);
      setReview(latest);
      if (latest?.status === 'pending') setReviewFeedback('The review is still pending.');
    } catch {
      setReviewFeedback('Could not check the review. Please try again.');
    } finally {
      setCheckingReview(false);
    }
  };

  return (
    <ModalOverlay onClose={onClose} className="fixed inset-0 z-[80] flex items-center justify-center bg-black/50 p-4">
      <div className="flex max-h-[90vh] w-full max-w-lg flex-col overflow-hidden rounded-lg bg-white shadow-xl dark:bg-slate-900">
        <div className="flex items-center justify-between border-b border-gray-200 px-6 py-4 dark:border-slate-700">
          <div className="min-w-0">
            <h2 className="text-lg font-semibold text-navy-900 dark:text-white">{isEvidence ? 'Update Evidence' : 'Upload New Version'}</h2>
            <p className="flex items-center gap-1.5 truncate text-sm text-gray-500 dark:text-slate-400"><FileText className="h-3.5 w-3.5 flex-shrink-0" />{file.name}</p>
          </div>
          <button onClick={onClose} className="flex-shrink-0 text-gray-500 hover:text-gray-700 dark:text-slate-400" aria-label="Close">
            <X className="h-5 w-5" />
          </button>
        </div>

        <div className="flex-1 overflow-y-auto px-6 py-5 space-y-4">
          {isLoading ? (
            <p className="text-sm text-gray-500 dark:text-slate-400">Loading…</p>
          ) : awaitingReview ? (
            <div className="space-y-2 text-sm text-slate-700 dark:text-slate-200">
              <p className="font-semibold">{review.isObsoleteRequest ? 'Obsolescence request under review' : 'This document is awaiting review'}</p>
              <p>{review.isObsoleteRequest
                ? 'Ask the reviewer to resolve the obsolescence request before updating this document.'
                : 'Ask the reviewer to request a correction in Approvals before uploading the replacement.'}</p>
              {review.approvalId && <a className="inline-block font-medium text-blue-700 underline dark:text-blue-300" href={`/approvals?${new URLSearchParams({ approvalId: review.approvalId, documentId })}`} target="_blank" rel="noreferrer">Open review in a new tab</a>}
              <p>Keep this window open. After the review changes, check its status to continue with the selected file.</p>
              <p role="status">{reviewFeedback}</p>
            </div>
          ) : (
            <>
              {error && (
                <div className="flex gap-2 rounded border border-red-200 bg-red-50 p-3 text-sm text-red-700 dark:border-red-900 dark:bg-red-900/20 dark:text-red-300">
                  <AlertCircle className="h-4 w-4 flex-shrink-0" /> {error}
                </div>
              )}
              {currentVersionDisplay && (
                <p className="text-sm text-gray-500 dark:text-slate-400">{isEvidence ? 'Current evidence version:' : 'Current version:'} <span className="font-medium text-navy-900 dark:text-white">{currentVersionDisplay}</span></p>
              )}
              {isEvidence && (
                <div className="rounded border border-blue-200 bg-blue-50 px-3 py-2 text-sm text-blue-900 dark:border-blue-900 dark:bg-blue-900/20 dark:text-blue-100">
                  This update is saved directly as evidence for the selected ISO cycle. It does not enter document approval, and the previous cycle's evidence version remains retained.
                </div>
              )}
              <Field label="File Name" required>
                <div className="flex items-center overflow-hidden rounded border border-gray-300 bg-white dark:border-slate-600 dark:bg-slate-800">
                  <input
                    value={fileNameBase}
                    onChange={(e) => setFileNameBase(e.target.value)}
                    disabled={formLocked}
                    className="min-w-0 flex-1 border-0 bg-transparent px-3 py-2 text-sm text-navy-900 outline-none dark:text-white"
                  />
                  {fileExtension && (
                    <span className="flex-shrink-0 whitespace-nowrap pr-3 text-sm text-gray-500 dark:text-slate-400">{fileExtension}</span>
                  )}
                </div>
              </Field>
              {isEvidence && <Field label="Audit cycle" required>
                <select value={auditCycleId} onChange={(event) => setAuditCycleId(event.target.value)} className={inputClass} disabled={formLocked || evidenceCycles.length === 0}>
                  <option value="">{evidenceCycles.length === 0 ? 'No open matching audit cycle is available' : 'Select an audit cycle...'}</option>
                  {evidenceCycles.map((cycle) => (
                    <option key={cycle.auditCycleId} value={cycle.auditCycleId}>
                      {cycle.name} · {cycle.startDate} to {cycle.endDate}{cycle.status === 'active' ? ' — Active' : ''}
                    </option>
                  ))}
                </select>
                <p className="mt-1 text-xs text-gray-500 dark:text-slate-400">This exact evidence version is retained against the selected cycle.</p>
              </Field>}
              {!isEvidence && <Field label="New Version" required>
                <input value={versionLabel} onChange={(e) => setVersionLabel(e.target.value)} placeholder="e.g. v2.0, Rev B" autoFocus className={inputClass} disabled={formLocked} />
              </Field>}
              {!isEvidence && <Field label="Description" required>
                <textarea value={description} onChange={(e) => setDescription(e.target.value)} rows={2} className={inputClass} disabled={formLocked} />
              </Field>}
              {!isEvidence && <Field label="Tags">
                <div className="flex max-h-28 flex-wrap gap-1.5 overflow-y-auto rounded border border-gray-300 bg-white p-2 dark:border-slate-600 dark:bg-slate-800">
                  {tagOptions.length === 0 && (
                    <span className="px-1 py-0.5 text-xs text-gray-400 dark:text-slate-500">No tags configured yet</span>
                  )}
                  {tagOptions.map((t) => {
                    const isSelected = tags.includes(t);
                    return (
                      <button
                        key={t}
                        type="button"
                        onClick={() => toggleTag(t)}
                        disabled={formLocked}
                        aria-pressed={isSelected}
                        className={`rounded-full border px-2.5 py-1 text-xs font-medium transition-colors ${
                          isSelected
                            ? 'border-[#3f8bca] bg-[#3f8bca]/10 text-[#2b6ca3] dark:border-[#3f8bca] dark:bg-[#3f8bca]/20 dark:text-[#8fc4ea]'
                            : 'border-gray-300 bg-white text-gray-600 hover:border-[#3f8bca]/50 dark:border-slate-600 dark:bg-slate-800 dark:text-slate-300'
                        }`}
                      >
                        {t}
                      </button>
                    );
                  })}
                  <button
                    type="button"
                    onClick={() => toggleTag('OTHER')}
                    disabled={formLocked}
                    aria-pressed={isOtherTag}
                    className={`rounded-full border px-2.5 py-1 text-xs font-medium transition-colors ${
                      isOtherTag
                        ? 'border-[#3f8bca] bg-[#3f8bca]/10 text-[#2b6ca3] dark:border-[#3f8bca] dark:bg-[#3f8bca]/20 dark:text-[#8fc4ea]'
                        : 'border-gray-300 bg-white text-gray-600 hover:border-[#3f8bca]/50 dark:border-slate-600 dark:bg-slate-800 dark:text-slate-300'
                    }`}
                  >
                    Other
                  </button>
                </div>
                {isOtherTag && (
                  <input
                    type="text"
                    value={customTags}
                    onChange={(e) => setCustomTags(e.target.value)}
                    placeholder="Specify tags, comma-separated..."
                    autoFocus
                    disabled={formLocked}
                    className={`mt-2 ${inputClass}`}
                  />
                )}
                <p className="mt-1 text-xs text-gray-500 dark:text-slate-400">Select any number of tags, or none.</p>
              </Field>}
              {!isEvidence && <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <Field label="Category" required>
                  <select value={category} onChange={(e) => setCategory(e.target.value)} className={inputClass} disabled={formLocked}>
                    <option value="">Select…</option>
                    {categoryOptions.map((c) => <option key={c} value={c}>{c}</option>)}
                  </select>
                </Field>
                <Field label="Department" required>
                  <select value={department} onChange={(e) => setDepartment(e.target.value)} className={inputClass} disabled={formLocked}>
                    <option value="">Select…</option>
                    {departmentOptions.map((d) => <option key={d} value={d}>{d}</option>)}
                  </select>
                </Field>
              </div>}
              {!isEvidence && <Field label="Owner" required>
                <select value={ownerId} onChange={(e) => setOwnerId(e.target.value)} className={inputClass} disabled={!canChangeOwner || formLocked}>
                  <option value="">Select…</option>
                  {users.map((user) => <option key={user.userId} value={user.userId}>{user.fullName}</option>)}
                </select>
                {!canChangeOwner && (
                  <p className="mt-1 text-xs text-gray-500 dark:text-slate-400">Only the current file owner or a Full Access user can change the file owner.</p>
                )}
              </Field>}
              {showWorkflowChoices && (
                <Field label="Approval Notes">
                  <textarea
                    value={approvalNotes}
                    onChange={(event) => setApprovalNotes(event.target.value)}
                    rows={2}
                    placeholder="Optional notes for QA reviewers..."
                    className={inputClass}
                  />
                </Field>
              )}
              {!isEvidence && <div className="rounded border border-blue-200 bg-blue-50 px-3 py-2 text-xs text-blue-800 dark:border-blue-900 dark:bg-blue-900/20 dark:text-blue-200">
                {releaseDirectly ? 'This version is released directly and is exempt from a DMS Document ID.' : showWorkflowChoices
                  ? 'This upload creates a new controlled revision. Save it as Draft, or submit the new revision to QA for approval.'
                  : 'This upload updates the revision already in the active correction/review workflow.'}
              </div>}
            </>
          )}
        </div>

        <div className="flex flex-col-reverse gap-3 border-t border-gray-200 px-6 py-4 dark:border-slate-700 sm:flex-row">
          <Button onClick={onClose} disabled={savingAction !== null} variant="secondary" className="flex-1">Cancel</Button>
          {awaitingReview ? (
            <Button onClick={checkReview} disabled={checkingReview} className="flex-1">
              {checkingReview ? 'Checking…' : 'Check review status'}
            </Button>
          ) : isEvidence ? (
            <Button onClick={() => handleUpload('release')} disabled={isLoading || savingAction !== null || !isFormValid} title={!isFormValid ? 'Select an audit cycle before saving this evidence update' : undefined} className="flex-1">
              {savingAction ? 'Saving...' : 'Save Evidence Update'}
            </Button>
          ) : releaseDirectly ? (
            <Button onClick={() => handleUpload('release')} disabled={isLoading || savingAction !== null || !isFormValid} className="flex-1">
              {savingAction ? 'Uploading...' : 'Upload and Release'}
            </Button>
          ) : showWorkflowChoices ? (
            <>
              <Button onClick={() => handleUpload('draft')} disabled={isLoading || savingAction !== null || !isFormValid} variant="secondary" title={!isFormValid ? 'Please fill in every field' : undefined} className="flex-1">
                {savingAction === 'draft' ? 'Saving...' : 'Save as Draft'}
              </Button>
              <Button onClick={() => handleUpload('submit')} disabled={isLoading || savingAction !== null || !isFormValid || !canSubmitForApproval} title={!canSubmitForApproval ? 'You do not have Submit for Approval permission' : !isFormValid ? 'Please fill in every field' : undefined} className="flex-1">
                {savingAction === 'submit' ? 'Submitting...' : 'Submit for Approval'}
              </Button>
            </>
          ) : (
            <Button onClick={() => handleUpload('draft')} disabled={isLoading || savingAction !== null || !isFormValid} title={!isFormValid ? 'Please fill in every field' : undefined} className="flex-1">
              {savingAction ? 'Uploading...' : 'Upload New Version'}
            </Button>
          )}
        </div>
      </div>
    </ModalOverlay>
  );
}

function Field({ label, required, children }: { label: string; required?: boolean; children: ReactNode }) {
  return (
    <div>
      <label className="mb-1 block text-sm font-medium text-navy-900 dark:text-white">
        {label} {required && <span className="text-red-500">*</span>}
      </label>
      {children}
    </div>
  );
}
