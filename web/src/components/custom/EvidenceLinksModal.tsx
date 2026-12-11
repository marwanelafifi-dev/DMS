import { useEffect, useState } from 'react';
import { X } from 'lucide-react';
import { apiClient } from '../../utils/api';
import { ModalOverlay } from '../ui/ModalOverlay';

interface EvidenceLink {
  evidenceLinkId: string;
  documentId: string;
  title: string;
  programmeYear: number;
  deletedAt?: string | null;
}

interface Candidate { documentId: string; title: string; fileName?: string; folderId: string }
interface Cycle { auditCycleId: string; name: string; standard: string; status: string }

export function EvidenceLinksModal({ documentId, parentFolderId, standard, currentCycleId, canEdit, onClose, onChanged }: {
  documentId: string;
  parentFolderId?: string | null;
  standard: string;
  currentCycleId?: string;
  canEdit: boolean;
  onClose: () => void;
  onChanged?: () => void;
}) {
  const [links, setLinks] = useState<EvidenceLink[]>([]);
  const [candidates, setCandidates] = useState<Candidate[]>([]);
  const [cycles, setCycles] = useState<Cycle[]>([]);
  const [selectedDocument, setSelectedDocument] = useState('');
  const [selectedCycle, setSelectedCycle] = useState('');
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [confirmRemove, setConfirmRemove] = useState<string | null>(null);

  const loadLinks = async () => {
    const response = await apiClient.getEvidenceLinks(documentId);
    if (!response.success) throw new Error(response.error || 'Could not load evidence links');
    setLinks(response.data || []);
  };

  useEffect(() => {
    let active = true;
    setLoading(true);
    const load = async () => {
      try {
        await loadLinks();
        if (canEdit && parentFolderId) {
          const [documents, auditCycles] = await Promise.all([apiClient.getDocuments(parentFolderId), apiClient.getAuditCycles()]);
          if (!documents.success || !auditCycles.success) throw new Error(documents.error || auditCycles.error || 'Could not load documents or audit cycles');
          if (!active) return;
          setCandidates((documents.data || []).filter((item: Candidate) => item.folderId === parentFolderId && item.documentId !== documentId));
          const available = (auditCycles.data || []).filter((cycle: Cycle) => cycle.standard === standard && cycle.status !== 'completed');
          setCycles(available);
          setSelectedCycle(available.find((cycle: Cycle) => cycle.auditCycleId === currentCycleId)?.auditCycleId || available.find((cycle: Cycle) => cycle.status === 'active')?.auditCycleId || available[0]?.auditCycleId || '');
        }
      } catch (err: any) {
        if (active) setError(err?.response?.data?.error || err.message || 'Could not load evidence links');
      } finally { if (active) setLoading(false); }
    };
    void load();
    return () => { active = false; };
  }, [documentId, parentFolderId, canEdit, standard, currentCycleId]);

  const add = async () => {
    setBusy(true); setError('');
    try {
      const result = await apiClient.createEvidenceLink({ evidenceDocumentId: documentId, relatedDocumentId: selectedDocument, auditCycleId: selectedCycle });
      if (!result.success) throw new Error(result.error || 'Could not add the link');
      await loadLinks(); setSelectedDocument(''); onChanged?.();
    } catch (err: any) { setError(err?.response?.data?.error || err.message || 'Could not add the link'); }
    finally { setBusy(false); }
  };

  const remove = async (id: string) => {
    setBusy(true); setError('');
    try {
      const result = await apiClient.deleteEvidenceLink(id);
      if (!result.success) throw new Error(result.error || 'Could not remove the link');
      await loadLinks(); setConfirmRemove(null); onChanged?.();
    } catch (err: any) { setError(err?.response?.data?.error || err.message || 'Could not remove the link'); }
    finally { setBusy(false); }
  };

  return (
    <ModalOverlay onClose={onClose} className="fixed inset-0 z-[70] flex items-center justify-center bg-slate-950/45 p-4">
      <div className="w-full max-w-xl rounded-[6px] bg-white shadow-xl dark:bg-slate-900" role="dialog" aria-modal="true" aria-label="Evidence links">
        <div className="flex items-start justify-between border-b border-[#e2e8f0] px-5 py-4 dark:border-white/10">
          <div><h2 className="section-heading">Linked policy / process documents</h2><p className="mt-1 text-sm text-[#64748b]">Only documents you can access are listed.</p></div>
          <button onClick={onClose} className="rounded p-1 text-[#64748b] hover:bg-slate-100 dark:hover:bg-slate-800" aria-label="Close evidence links"><X className="h-5 w-5" /></button>
        </div>
        <div className="max-h-[70vh] space-y-4 overflow-y-auto px-5 py-4">
          {error && <p role="alert" className="rounded bg-red-50 p-3 text-sm text-red-700 dark:bg-red-950/30 dark:text-red-200">{error}</p>}
          {loading ? <p className="text-sm text-[#64748b]">Loading links…</p> : links.length ? links.map((link) => (
            <div key={link.evidenceLinkId} className="flex flex-wrap items-center justify-between gap-2 border-b border-[#edf1f5] py-2 dark:border-white/10">
              <div className="min-w-0"><p className="break-words text-sm font-medium text-[#26334d] dark:text-white">{link.title}</p><p className="text-xs text-[#718198]">{link.deletedAt ? 'In Recycle Bin · ' : ''}Audit programme {link.programmeYear}</p></div>
              {canEdit && (confirmRemove === link.evidenceLinkId ? <div className="flex items-center gap-2 text-sm"><button disabled={busy} onClick={() => void remove(link.evidenceLinkId)} className="font-medium text-red-700">Confirm remove</button><button disabled={busy} onClick={() => setConfirmRemove(null)}>Cancel</button></div> : <button disabled={busy} onClick={() => setConfirmRemove(link.evidenceLinkId)} className="text-sm font-medium text-red-700" aria-label={`Remove link to ${link.title}`}>Remove</button>)}
            </div>
          )) : <p className="text-sm text-[#64748b]">No accessible linked documents were found.</p>}
          {!loading && canEdit && parentFolderId && <div className="space-y-3 rounded border border-[#dbe2ec] p-3 dark:border-white/10">
            <h3 className="text-sm font-semibold text-[#26334d] dark:text-white">Add a linked document</h3>
            <label className="block text-sm">Audit cycle<select aria-label="Audit cycle for evidence link" value={selectedCycle} onChange={(e) => setSelectedCycle(e.target.value)} className="field-control mt-1 w-full"><option value="">Select an open audit cycle</option>{cycles.map((cycle) => <option value={cycle.auditCycleId} key={cycle.auditCycleId}>{cycle.name}</option>)}</select></label>
            <label className="block text-sm">Policy or process document<select aria-label="Policy or process document" value={selectedDocument} onChange={(e) => setSelectedDocument(e.target.value)} className="field-control mt-1 w-full"><option value="">Select a document</option>{candidates.map((candidate) => <option key={candidate.documentId} value={candidate.documentId}>{candidate.fileName || candidate.title}</option>)}</select></label>
            <p className="text-xs text-[#64748b]">Choose a document from the parent process folder. Existing links for other audit cycles are retained.</p>
            <button onClick={() => void add()} disabled={busy || !selectedCycle || !selectedDocument} className="rounded bg-[#2d3d80] px-3 py-2 text-sm font-medium text-white disabled:opacity-50">Add link</button>
          </div>}
        </div>
      </div>
    </ModalOverlay>
  );
}
