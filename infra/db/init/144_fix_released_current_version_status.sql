-- Reconcile only the current version of a released document where the most
-- recent per-document workflow explicitly records an approved release. Do not
-- infer a reviewer or timestamp, and do not change historic versions.
WITH latest_approval AS (
    SELECT DISTINCT ON (document_id)
        document_id, version_id, current_stage, status
    FROM dms_approval_documents
    ORDER BY document_id, created_at DESC, approval_document_id DESC
)
UPDATE dms_document_versions v
SET status = 'released', updated_at = now()
FROM dms_documents d
JOIN latest_approval a ON a.document_id = d.document_id
WHERE d.current_version_id = v.version_id
  AND v.document_id = d.document_id
  AND a.version_id = v.version_id
  AND d.status = 'released'
  AND a.current_stage = 'released'
  AND a.status = 'approved'
  AND v.status IN ('draft', 'pending_approval')
  AND v.deleted_at IS NULL;
