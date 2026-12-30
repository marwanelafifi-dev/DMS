// User & Auth
export interface User {
  userId: string;
  fullName: string;
  email: string;
  role: string | null;
  department?: string | null;
  isActive: boolean;
  createdAt: string;
  lastLogin?: string;
  avatarUrl?: string | null;
}

// Folder
export interface Folder {
  folderId: string;
  name: string;
  description?: string;
  classification?: string;
  department?: string;
  tags?: string[];
  parentFolderId?: string;
  ownerId: string;
  managerIds?: string[];
  vpIds?: string[];
  owner?: User;
  createdAt: string;
  updatedAt: string;
  isArchived: boolean;
  children?: Folder[];
}

// Document
export type DocumentOrigin = 'Internal' | 'External';
export type DocumentOwner = Pick<User, 'userId' | 'fullName'>;

export interface Document {
  documentId: string;
  folderId: string;
  currentVersionId?: string;
  trackingCode?: string;
  originalDocumentId?: string | null;
  hasDocId?: boolean;
  ownerId?: string;
  owner?: DocumentOwner;
  folder?: Folder;
  name: string;
  title?: string; // Alias for name
  description?: string;
  fileName: string;
  fileSize: number;
  versionLabel?: string | null;
  contentType: string;
  status: 'draft' | 'pending_approval' | 'qa_review' | 'manager_review' | 'correction_in_progress' | 'qa_final_review' | 'vp_approval' | 'released' | 'rejected' | 'archived' | 'obsolete';
  hasPendingObsoleteRequest?: boolean;
  uploadedBy: string;
  uploadedByUser?: User;
  uploadedAt: string;
  createdAt?: string; // Alias for uploadedAt
  updatedAt: string;
  modifiedAt?: string; // Display-friendly alias for updatedAt
  checkoutStatus?: 'checked_out' | 'checked_in';
  checkedOutBy?: string;
  checkedOutByName?: string;
  checkedOutAt?: string;
  checkedOutExpires?: string;
  // Populated from the document's most recent approval batch (if any) — tells you
  // which stage of the C-Doc Workflow it's actually sitting in, since `status` above
  // only ever says the generic "pending_approval" for the whole review period.
  approvalStage?: 'qa_review' | 'manager_review' | 'final_release' | 'vp_approval' | 'released' | 'rejected' | 'obsolete' | null;
  approvalStatus?: 'pending' | 'correction_requested' | 'approved' | 'rejected' | null;
  approvalId?: string | null;
  department?: string;
  category?: string;
  documentOrigin?: DocumentOrigin;
  // Present for a currently displayed Evidence version only. Full historic
  // version-to-cycle records are returned by the document detail endpoint.
  evidenceCycleNames?: string[];
  // The controlled process documents this evidence file is explicitly linked
  // to for coverage. This is distinct from the free-text evidence description.
  evidenceTargetFileNames?: string[];
  tags?: string[];
  versions?: DocumentVersion[];
}

// Immutable KnowledgeTree metadata imported into the separate Legacy Archive.
// This is intentionally distinct from DocumentVersion/New-DMS workflow history.
export interface LegacyMetadataField {
  name: string;
  value: string | null;
}

export interface LegacyMetadataSnapshot {
  metadataVersionId: number;
  metadataVersion: number;
  snapshotDate?: string | null;
  legacyContentVersionId?: number | null;
  isCurrentAtMigration: boolean;
  sourceSystem: string;
  associatedFile?: LegacyAssociatedFile | null;
  fields: LegacyMetadataField[];
}

export interface LegacyAssociatedFile {
  legacyContentVersionId: number;
  originalFileName: string;
  majorVersion: number;
  minorVersion: number;
  versionLabel: string;
  fileDate?: string | null;
  fileSizeBytes?: number | null;
  fileStatus: string;
  isAvailable: boolean;
  viewUrl?: string | null;
  downloadUrl?: string | null;
}

export interface LegacyMetadataHistory {
  hasLegacyMetadataHistory: boolean;
  legacyDocumentId: number | null;
  sourceSystem: string | null;
  snapshots: LegacyMetadataSnapshot[];
}

// Document Version
export interface DocumentVersion {
  versionId: string;
  documentId: string;
  version: number;
  versionNumber?: number; // Alias for version
  uploadedBy: string;
  uploadedByUser?: User;
  uploadedAt: string;
  createdAt?: string; // Alias for uploadedAt
  changeNotes?: string;
  fileSize: number;
}

// Checkout
export interface Checkout {
  checkoutId: string;
  documentId: string;
  document?: Document;
  checkedOutBy: string;
  checkedOutByUser?: User;
  checkedOutAt: string;
  expiresAt: string;
  checkedInAt?: string;
  checkedInBy?: string;
}

// Approval
export interface Approval {
  approvalId: string;
  versionId?: string;
  versionNumber?: string;
  documentId: string;
  document?: Document;
  submittedBy?: string;
  submittedByUser?: User;
  submittedAt: string;
  approvalStatus: 'pending' | 'approved' | 'rejected';
  approvedBy?: string;
  approvedByUser?: User;
  approvedAt?: string;
  rejectionReason?: string;
  comments?: string;
}

// Task
export interface Task {
  taskId: string;
  title: string;
  description?: string;
  tags: string[];
  // General tasks are independent work items; pcar is reserved for an audit
  // finding raised against an already-released document.
  taskType: 'task' | 'review' | 'correction' | 'rca' | 'audit_action' | 'other' | 'pcar';
  auditStage?: 'preparation' | 'internal_audit' | 'external_audit';
  taskNumber?: string;
  sourceType?: string;
  sourceReference?: string;
  departmentFolderId?: string;
  departmentFolderName?: string;
  submittedAt?: string;
  submittedById?: string;
  cancelReason?: string;
  similarElsewhere?: boolean;
  similarWhere?: string;
  riskUpdate?: string;
  riskReference?: string;
  qmsChangeNeeded?: boolean;
  qmsChangeReference?: string;
  findingNumber?: string;
  findingSeverity?: 'observation' | 'minor_ncr' | 'major_ncr';
  standardClause?: string;
  auditorNotes?: string;
  auditReference?: string;
  auditDate?: string;
  auditStandard?: 'ISO 9001:2015' | 'ISO 27001:2022';
  auditCycleId?: string;
  auditRecordId?: string;
  documentId?: string;
  folderId?: string;
  // Only set for a correction task spawned by a QA/Manager rejection in the
  // Document Workflow — those genuinely need the corrected file re-uploaded
  // before resubmission. A self-filed PCAR can reference a document (for
  // context) without ever having one; requiring a re-upload from it too
  // would block it from ever being submitted at all.
  approvalId?: string;
  workflowStage?: 'qa_review' | 'manager_review' | 'final_release' | 'vp_approval' | 'released';
  document?: Document;
  // Exactly one of assignedTo / assignedToGroupId is ever set — a group
  // assignment is one shared task visible to every member.
  assignedTo?: string;
  assignedToUser?: User;
  assignedToGroupId?: string;
  assignedToGroupName?: string;
  // Sent for group-assigned work so readiness views can show the work to
  // each responsible group member without expanding it into duplicate tasks.
  assignedToGroupMemberIds?: string[];
  assignedBy: string;
  assignedByUser?: User;
  status: 'open' | 'in_progress' | 'submitted' | 'done' | 'completed' | 'cancelled';
  // Resource-scoped task authority supplied by the API for the signed-in
  // user. True for the assignee or a linked-folder owner/manager.
  canManage?: boolean;
  // An open task's description is editable only by its creator, Quality, or
  // Full Access. This is deliberately narrower than task-management rights.
  canEditDescription?: boolean;
  rcaText?: string;
  correctionText?: string;
  preventiveActions?: string;
  qaReviewNotes?: string;
  effectivenessResult?: 'effective' | 'ineffective';
  qaReviewedAt?: string;
  priority: 'low' | 'medium' | 'high' | 'critical';
  dueDate: string;
  createdAt: string;
  // Advances on every status change — for a submitted/resubmitted PCAR this
  // is the real submission timestamp, since nothing else tracks that
  // separately.
  updatedAt?: string;
  completedAt?: string;
  completedBy?: string;
}

// Reminder
// Mirrors ReminderService.GetUserRemindersAsync — the API has no message/isRead
// concept, only a delivery channel plus sent state.
export type ReminderChannel = 'APP' | 'EMAIL' | 'BOTH';
export type ReminderRecurrence = 'once' | 'weekly' | 'monthly' | 'quarterly' | 'semiannual' | 'yearly';

export interface Reminder {
  reminderId: string;
  taskId: string;
  task?: Pick<Task, 'taskId' | 'title' | 'status'> & { description?: string | null };
  recipientId?: string;
  recipient?: Pick<User, 'userId' | 'fullName' | 'email'>;
  reminderType: ReminderChannel;
  recurrence?: ReminderRecurrence;
  dueDate: string;
  isSent: boolean;
  sentAt?: string | null;
  createdAt: string;
}

// Folder Permission
export interface FolderPermission {
  permissionId: string;
  folderId: string;
  userId: string;
  role: 'Reader' | 'Writer' | 'Manager';
  grantedAt: string;
  grantedBy?: string;
}

// Audit Trail
export interface AuditTrail {
  logId: string;
  userId: string;
  user?: User;
  action: string;
  metadata?: Record<string, any>;
  createdAt: string;
}

// Workflow Timeline
export interface WorkflowTimeline {
  step: number;
  action: string;
  actor: User;
  timestamp: string;
  status: 'completed' | 'pending' | 'failed';
  comments?: string;
}

// API Response
export interface ApiResponse<T = any> {
  success: boolean;
  data?: T;
  error?: string;
  message?: string;
  count?: number;
  page?: number;
  pageSize?: number;
  totalCount?: number;
  totalPages?: number;
}

// Pagination
export interface PaginationParams {
  page: number;
  limit: number;
  sortBy?: string;
  sortOrder?: 'asc' | 'desc';
}

// Filter
export interface FilterParams {
  status?: string;
  role?: string;
  userId?: string;
  folderId?: string;
  dateFrom?: string;
  dateTo?: string;
  search?: string;
}
