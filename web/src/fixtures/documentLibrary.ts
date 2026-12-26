import type { Document, DocumentOwner, Folder, User } from '../types';

export const requiredLibraryExtensions = ['txt', 'doc', 'docx', 'xlsx', 'pptx', 'pdf', 'png'] as const;

export type RequiredLibraryFileExtension = (typeof requiredLibraryExtensions)[number];
export type LibraryFileExtension = RequiredLibraryFileExtension | 'jpg' | 'jpeg' | 'file';

type TextPreview = { kind: 'text'; content: string };
type MarkdownPreview = { kind: 'markdown'; content: string };
type WordPreview = { kind: 'word'; title: string; paragraphs: string[]; totalParagraphs?: number; renderNotice?: string };
// `rowNumbers` is only present for sheets parsed from a real uploaded workbook
// (see officeParser's parseExcelDocument) — it renders as a real spreadsheet grid
// (column-letter headers, row-number gutter, cells at their real position).
// Curated fixture sheets below use semantic column names instead and omit it,
// rendering as a plain labeled table.
export type SpreadsheetSheet = { name: string; columns: string[]; rowNumbers?: number[]; rows: string[][]; totalRows?: number; totalColumns?: number };
type SpreadsheetPreview = { kind: 'spreadsheet'; sheets: SpreadsheetSheet[] };
type PresentationPreview = { kind: 'presentation'; slides: Array<{ title: string; bullets: string[] }>; totalSlides?: number; renderNotice?: string };
type PdfPreview = { kind: 'pdf'; url: string };
// `ocrText` is the file's own OCR/Docling-extracted text, when available — it
// powers in-preview search for images, which otherwise have no text content
// to search at all. Absent for fixture images and for a real upload before
// OCR completes.
type ImagePreview = { kind: 'image'; url: string; alt: string; ocrText?: string };
type OfficeEmbedPreview = { kind: 'office-embed'; url: string };
type LoadingPreview = { kind: 'loading'; message: string };
type UnavailablePreview = { kind: 'unavailable'; message: string };

export type LibraryPreview = TextPreview | MarkdownPreview | WordPreview | SpreadsheetPreview | PresentationPreview | PdfPreview | ImagePreview | OfficeEmbedPreview | LoadingPreview | UnavailablePreview;

export interface MockLibraryDocument extends Document {
  extension: LibraryFileExtension;
  folderName: string;
  department: string;
  owner: DocumentOwner;
  createdAt: string;
  modifiedAt: string;
  tags: string[];
  preview: LibraryPreview;
  sourceUrl?: string;
  fallbackDownload?: {
    fileName: string;
    content: string;
  };
}

const owner: User = {
  userId: 'user-manager',
  fullName: 'A. Khaled',
  email: 'a.khaled@si-ware.com',
  role: 'Manager',
  isActive: true,
  createdAt: '2025-01-08T08:00:00.000Z',
};

const libraryOwners = {
  operations: { ...owner, userId: 'user-operations', fullName: 'Omar Hassan', email: 'omar.hassan@si-ware.com' },
  quality: { ...owner, userId: 'user-quality', fullName: 'Mona Saleh', email: 'mona.saleh@si-ware.com', role: 'QA' as const },
  audit: { ...owner, userId: 'user-audit', fullName: 'Rami Faraj', email: 'rami.faraj@si-ware.com' },
  hr: { ...owner, userId: 'user-hr', fullName: 'Nadia Ibrahim', email: 'nadia.ibrahim@si-ware.com', role: 'Manager' as const },
  it: { ...owner, userId: 'user-it', fullName: 'Youssef Adel', email: 'youssef.adel@si-ware.com' },
};

export const mockLibraryFolders: Folder[] = [
  {
    folderId: 'folder-1',
    name: 'Folder 1',
    description: 'Quality and production reference documents',
    ownerId: owner.userId,
    createdAt: '2026-01-10T08:00:00.000Z',
    updatedAt: '2026-07-21T09:42:00.000Z',
    isArchived: false,
  },
  {
    folderId: 'folder-2',
    name: 'Folder 2',
    description: 'Security, training, and records documents',
    ownerId: owner.userId,
    createdAt: '2026-02-03T08:00:00.000Z',
    updatedAt: '2026-07-20T16:10:00.000Z',
    isArchived: false,
  },
];

function createPdfDataUrl(title: string, subtitle: string) {
  const content = [
    'BT',
    '/F1 22 Tf',
    '72 720 Td',
    `(${title}) Tj`,
    '0 -34 Td',
    '/F1 12 Tf',
    `(${subtitle}) Tj`,
    'ET',
  ].join('\n');
  const objects = [
    '1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj',
    '2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj',
    '3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj',
    `4 0 obj\n<< /Length ${content.length} >>\nstream\n${content}\nendstream\nendobj`,
    '5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj',
  ];

  let pdf = '%PDF-1.4\n';
  const offsets = objects.map((object) => {
    const offset = pdf.length;
    pdf += `${object}\n`;
    return offset;
  });
  const xrefOffset = pdf.length;
  pdf += `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n`;
  pdf += offsets.map((offset) => `${String(offset).padStart(10, '0')} 00000 n \n`).join('');
  pdf += `trailer\n<< /Size ${objects.length + 1} /Root 1 0 R >>\nstartxref\n${xrefOffset}\n%%EOF`;

  return `data:application/pdf;charset=utf-8,${encodeURIComponent(pdf)}`;
}

interface DocumentSeed {
  id: string;
  folderId: 'folder-1' | 'folder-2';
  fileName: string;
  extension: RequiredLibraryFileExtension;
  fileSize: number;
  contentType: string;
  status: Document['status'];
  department: string;
  owner: User;
  createdAt: string;
  modifiedAt: string;
  tags: string[];
  description: string;
  preview: LibraryPreview;
}

function createDocument(seed: DocumentSeed): MockLibraryDocument {
  const folderName = mockLibraryFolders.find((folder) => folder.folderId === seed.folderId)?.name;
  if (!folderName) throw new Error(`Unknown fixture folder: ${seed.folderId}`);
  const fallbackContent = seed.preview.kind === 'text'
    ? seed.preview.content
    : seed.preview.kind === 'word'
      ? [seed.preview.title, ...seed.preview.paragraphs].join('\n\n')
      : seed.preview.kind === 'presentation'
        ? seed.preview.slides.map((slide) => `${slide.title}\n${slide.bullets.map((bullet) => `- ${bullet}`).join('\n')}`).join('\n\n')
        : undefined;

  return {
    documentId: seed.id,
    currentVersionId: `${seed.id}-v1`,
    folderId: seed.folderId,
    folderName,
    name: seed.fileName.replace(/\.[^.]+$/, ''),
    fileName: seed.fileName,
    extension: seed.extension,
    fileSize: seed.fileSize,
    contentType: seed.contentType,
    status: seed.status,
    department: seed.department,
    owner: seed.owner,
    ownerId: seed.owner.userId,
    createdAt: seed.createdAt,
    modifiedAt: seed.modifiedAt,
    tags: seed.tags,
    description: seed.description,
    preview: seed.preview,
    fallbackDownload: fallbackContent ? {
      fileName: `${seed.fileName}-preview.txt`,
      content: fallbackContent,
    } : undefined,
    uploadedBy: seed.owner.userId,
    uploadedByUser: seed.owner,
    uploadedAt: seed.createdAt,
    updatedAt: seed.modifiedAt,
    checkoutStatus: 'checked_in',
    versions: [{
      versionId: `${seed.id}-v1`,
      documentId: seed.id,
      version: 1,
      versionNumber: 1,
      uploadedBy: seed.owner.userId,
      uploadedByUser: seed.owner,
      uploadedAt: seed.createdAt,
      fileSize: seed.fileSize,
    }],
  };
}

const folder1Seeds: DocumentSeed[] = [
  {
    id: 'folder-1-txt', folderId: 'folder-1', fileName: 'Production Shift Handover.txt', extension: 'txt', fileSize: 3480,
    contentType: 'text/plain', status: 'released', department: 'Operations', owner: libraryOwners.operations,
    createdAt: '2026-07-15T07:30:00.000Z', modifiedAt: '2026-07-21T09:42:00.000Z', tags: ['Production', 'Internal'], description: 'Daily production handover notes',
    preview: { kind: 'text', content: 'Production Shift Handover\n\nLine 2 completed calibration without deviations.\nOpen action: verify replacement sensor stock before the next shift.\nOwner: Production Operations.' },
  },
  {
    id: 'folder-1-doc', folderId: 'folder-1', fileName: 'Supplier Audit Checklist.doc', extension: 'doc', fileSize: 184320,
    contentType: 'application/msword', status: 'pending_approval', department: 'Quality Assurance', owner: libraryOwners.audit,
    createdAt: '2026-06-04T10:15:00.000Z', modifiedAt: '2026-07-20T16:10:00.000Z', tags: ['Audit', 'Quality'], description: 'Legacy supplier audit checklist',
    preview: { kind: 'word', title: 'Supplier Audit Checklist', paragraphs: ['Confirm the supplier quality certificate is current.', 'Review incoming inspection records and corrective actions.', 'Record the audit outcome and required follow-up date.'] },
  },
  {
    id: 'folder-1-docx', folderId: 'folder-1', fileName: 'Quality Management Manual.docx', extension: 'docx', fileSize: 426240,
    contentType: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document', status: 'released', department: 'Quality Assurance', owner: libraryOwners.quality,
    createdAt: '2026-01-12T08:45:00.000Z', modifiedAt: '2026-07-18T14:22:00.000Z', tags: ['Controlled', 'Quality'], description: 'Controlled quality management manual',
    preview: { kind: 'word', title: 'Quality Management Manual', paragraphs: ['Purpose: define the quality management system used across production and laboratories.', 'Scope: applies to controlled processes, records, suppliers, and internal audits.', 'All printed copies are uncontrolled unless explicitly stamped.', 'Document control: version tracking and change management required.', 'Review frequency: annual or upon regulatory change.'] },
  },
  {
    id: 'folder-1-xlsx', folderId: 'folder-1', fileName: 'Production Metrics Q2.xlsx', extension: 'xlsx', fileSize: 96256,
    contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', status: 'released', department: 'Operations', owner: libraryOwners.operations,
    createdAt: '2026-07-01T09:00:00.000Z', modifiedAt: '2026-07-17T11:05:00.000Z', tags: ['Production', 'Quality'], description: 'Quarterly production performance metrics',
    preview: { kind: 'spreadsheet', sheets: [
      { name: 'Q2 Metrics', columns: ['Metric', 'April', 'May', 'June'], rows: [['First pass yield', '98.1%', '98.6%', '98.9%'], ['Downtime', '4.2 h', '3.8 h', '3.1 h'], ['Units inspected', '12,440', '13,090', '13,520'], ['Equipment availability', '96.5%', '97.2%', '97.8%']] },
      { name: 'Targets', columns: ['Metric', 'Target', 'Status'], rows: [['First pass yield', '98.5%', 'On track'], ['Downtime', '< 4.0 h', 'On track'], ['Equipment availability', '97.5%', 'Watch']] },
    ] },
  },
  {
    id: 'folder-1-pptx', folderId: 'folder-1', fileName: 'Operations Review Q2.pptx', extension: 'pptx', fileSize: 2846720,
    contentType: 'application/vnd.openxmlformats-officedocument.presentationml.presentation', status: 'draft', department: 'Operations', owner: libraryOwners.operations,
    createdAt: '2026-07-08T13:20:00.000Z', modifiedAt: '2026-07-16T08:30:00.000Z', tags: ['Production', 'Internal'], description: 'Quarterly operations review deck',
    preview: { kind: 'presentation', slides: [{ title: 'Q2 Operations Review', bullets: ['Production targets achieved at 99.2%', 'Calibration backlog reduced by 18%', 'Safety record: zero incidents'] }, { title: 'Performance Metrics', bullets: ['First pass yield: 98.9%', 'Equipment availability: 97.8%', 'On-time delivery: 99.5%'] }, { title: 'Next Quarter Priorities', bullets: ['Automate line clearance records', 'Complete supplier requalification', 'Implement predictive maintenance'] }] },
  },
  {
    id: 'folder-1-pdf', folderId: 'folder-1', fileName: 'Calibration Procedure SOP-204.pdf', extension: 'pdf', fileSize: 421888,
    contentType: 'application/pdf', status: 'released', department: 'Quality Assurance', owner: libraryOwners.quality,
    createdAt: '2026-03-11T11:00:00.000Z', modifiedAt: '2026-07-15T13:05:00.000Z', tags: ['Controlled', 'Quality', 'Production'], description: 'Approved production calibration procedure',
    preview: { kind: 'pdf', url: createPdfDataUrl('Calibration Procedure SOP-204', 'Controlled copy - view only') },
  },
  {
    id: 'folder-1-png', folderId: 'folder-1', fileName: 'si-ware-brand-reference.png', extension: 'png', fileSize: 58231,
    contentType: 'image/png', status: 'released', department: 'Human Resources', owner: libraryOwners.hr,
    createdAt: '2026-05-19T12:10:00.000Z', modifiedAt: '2026-07-14T10:40:00.000Z', tags: ['Controlled', 'Internal'], description: 'Approved corporate brand reference',
    preview: { kind: 'image', url: '/images/si-ware-logo.png', alt: 'Si-Ware corporate logo reference' },
  },
];

const folder2Seeds: DocumentSeed[] = [
  {
    id: 'folder-2-txt', folderId: 'folder-2', fileName: 'Incident Response Notes.txt', extension: 'txt', fileSize: 5120,
    contentType: 'text/plain', status: 'draft', department: 'IT', owner: libraryOwners.it,
    createdAt: '2026-07-20T14:30:00.000Z', modifiedAt: '2026-07-21T08:15:00.000Z', tags: ['Internal'], description: 'Security incident tabletop notes',
    preview: { kind: 'text', content: 'Incident Response Tabletop\n\nScenario: suspicious authentication activity detected.\nActions: isolate affected account, preserve logs, notify the incident commander.\nOutcome: escalation path verified successfully.' },
  },
  {
    id: 'folder-2-doc', folderId: 'folder-2', fileName: 'Training Attendance Register.doc', extension: 'doc', fileSize: 147456,
    contentType: 'application/msword', status: 'archived', department: 'Human Resources', owner: libraryOwners.hr,
    createdAt: '2025-09-08T09:30:00.000Z', modifiedAt: '2026-07-19T12:45:00.000Z', tags: ['Training', 'Internal'], description: 'Legacy training attendance register',
    preview: { kind: 'word', title: 'Training Attendance Register', paragraphs: ['Course: Controlled Document Handling', 'Department: Quality Assurance', 'Attendance verified by the training coordinator.'] },
  },
  {
    id: 'folder-2-docx', folderId: 'folder-2', fileName: 'Records Retention Schedule.docx', extension: 'docx', fileSize: 312320,
    contentType: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document', status: 'released', department: 'Finance', owner: libraryOwners.audit,
    createdAt: '2026-02-02T10:40:00.000Z', modifiedAt: '2026-07-18T09:20:00.000Z', tags: ['Controlled', 'Internal'], description: 'Corporate retention schedule',
    preview: { kind: 'word', title: 'Records Retention Schedule', paragraphs: ['Quality records: retain for seven years after supersession.', 'Training records: retain for the duration of employment plus three years.', 'Security logs: retain for twelve months unless placed on legal hold.', 'Financial records: retain per regulatory requirement (10 years).', 'Audit reports: retain indefinitely for historical reference.'] },
  },
  {
    id: 'folder-2-xlsx', folderId: 'folder-2', fileName: 'Quality KPI Tracker.xlsx', extension: 'xlsx', fileSize: 118784,
    contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', status: 'pending_approval', department: 'Quality Assurance', owner: libraryOwners.quality,
    createdAt: '2026-07-01T08:10:00.000Z', modifiedAt: '2026-07-17T15:30:00.000Z', tags: ['Quality', 'Audit'], description: 'Monthly quality KPI tracker',
    preview: { kind: 'spreadsheet', sheets: [
      { name: 'KPIs', columns: ['KPI', 'Target', 'Actual', 'Trend', 'Owner'], rows: [['CAPA closure', '30 days', '27 days', 'Improving', 'Quality'], ['Audit actions overdue', '0', '2', 'Watch', 'Audit'], ['Training compliance', '100%', '99.2%', 'Stable', 'HR'], ['Supplier audits completed', '12', '10', 'On track', 'Quality']] },
      { name: 'Notes', columns: ['Date', 'Note'], rows: [['Jul 1', 'Two overdue audit actions escalated to department heads'], ['Jul 10', 'Training compliance dipped due to new hires pending onboarding']] },
    ] },
  },
  {
    id: 'folder-2-pptx', folderId: 'folder-2', fileName: 'Security Awareness Briefing.pptx', extension: 'pptx', fileSize: 1974272,
    contentType: 'application/vnd.openxmlformats-officedocument.presentationml.presentation', status: 'released', department: 'IT', owner: libraryOwners.it,
    createdAt: '2026-06-22T11:25:00.000Z', modifiedAt: '2026-07-16T14:00:00.000Z', tags: ['Training', 'Internal'], description: 'Staff security awareness briefing',
    preview: { kind: 'presentation', slides: [{ title: 'Protect Company Information', bullets: ['Use approved storage locations', 'Report suspicious requests immediately', 'Do not share credentials'] }, { title: 'Access Hygiene', bullets: ['Use unique credentials', 'Lock unattended workstations', 'Enable multi-factor authentication'] }, { title: 'Incident Response', bullets: ['Know who to contact', 'Document incident details', 'Preserve evidence and logs'] }] },
  },
  {
    id: 'folder-2-pdf', folderId: 'folder-2', fileName: 'Emergency Response Plan.pdf', extension: 'pdf', fileSize: 638976,
    contentType: 'application/pdf', status: 'released', department: 'Operations', owner: libraryOwners.audit,
    createdAt: '2026-04-07T07:50:00.000Z', modifiedAt: '2026-07-15T09:10:00.000Z', tags: ['Controlled', 'Training'], description: 'Approved emergency response plan',
    preview: { kind: 'pdf', url: createPdfDataUrl('Emergency Response Plan', 'Controlled copy - view only') },
  },
  {
    id: 'folder-2-png', folderId: 'folder-2', fileName: 'si-ware-brand-reference-dark.png', extension: 'png', fileSize: 61440,
    contentType: 'image/png', status: 'released', department: 'Human Resources', owner: libraryOwners.hr,
    createdAt: '2026-05-19T12:15:00.000Z', modifiedAt: '2026-07-14T08:50:00.000Z', tags: ['Controlled'], description: 'Approved dark-background brand reference',
    preview: { kind: 'image', url: '/images/si-ware-logo-dark.png', alt: 'Si-Ware dark corporate logo reference' },
  },
];

export const mockLibraryDocuments: MockLibraryDocument[] = [
  ...folder1Seeds.map(createDocument),
  ...folder2Seeds.map(createDocument),
];

export function getMockDocumentsByFolder(folderId: string) {
  return mockLibraryDocuments.filter((document) => document.folderId === folderId);
}

export function getMockLibraryDocument(documentId: string) {
  return mockLibraryDocuments.find((document) => document.documentId === documentId);
}

// `document.status` only ever says the generic "pending_approval" for the whole
// review period — `approvalStage`/`approvalStatus` (from the document's most recent
// approval batch) say which C-Doc Workflow stage it's actually sitting in right now.
// Resolve those into the same specific status values the library's badges/labels
// already know how to render (qa_review / manager_review / qa_final_review /
// correction_in_progress) instead of leaving every in-review document looking
// identical regardless of stage.
export function resolveLibraryStatus(source: Document): Document['status'] {
  if (source.status !== 'pending_approval') return source.status;
  // A submitted document always gets an approval record in the same request
  // that sets it to pending_approval (see ApprovalsController.SubmitBatch) —
  // a missing approvalStage here means that lookup just hasn't caught up yet,
  // not that the document has no real stage. Default to the first real stage
  // rather than surface the generic, meaningless "In Review" fallback label.
  if (!source.approvalStage) return 'qa_review';

  if (source.approvalStatus === 'correction_requested') return 'correction_in_progress';

  switch (source.approvalStage) {
    case 'qa_review': return 'qa_review';
    case 'manager_review': return 'manager_review';
    case 'final_release': return 'qa_final_review';
    case 'vp_approval': return 'vp_approval';
    case 'released': return 'released';
    case 'rejected': return 'rejected';
    default: return source.status;
  }
}

export function createUnavailableLibraryDocument(source: Document, message: string): MockLibraryDocument {
  const candidateExtension = source.fileName.toLowerCase().split('.').pop() ?? 'file';
  const knownExtensions: readonly string[] = [...requiredLibraryExtensions, 'jpg', 'jpeg'];
  const extension = knownExtensions.includes(candidateExtension) ? candidateExtension as LibraryFileExtension : 'file';
  const folderName = source.folder?.name
    ?? mockLibraryFolders.find((folder) => folder.folderId === source.folderId)?.name
    ?? 'Document Library';

  return {
    ...source,
    name: source.name || source.fileName,
    fileName: source.fileName || source.name,
    fileSize: source.fileSize || 0,
    contentType: source.contentType || 'application/octet-stream',
    folderName,
    extension,
    status: resolveLibraryStatus(source),
    department: source.department ?? 'General',
    owner: source.owner ?? { userId: source.ownerId ?? '', fullName: 'Unknown owner' },
    createdAt: source.createdAt ?? source.uploadedAt,
    modifiedAt: source.modifiedAt ?? source.updatedAt,
    tags: source.tags ?? [],
    preview: { kind: 'unavailable', message },
  };
}
