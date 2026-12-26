-- Preview by default. Apply with psql -v ON_ERROR_STOP=1 -v apply=true
-- -v actor_id=<active DMS user UUID> after deploying the Doc ID exemption.
\set ON_ERROR_STOP on
\if :{?apply}
\else
  \set apply false
\endif
\if :{?actor_id}
\else
  \set actor_id ''
\endif

BEGIN;

\if :apply
  CREATE TEMP TABLE exempt_id_actor ON COMMIT DROP AS
  SELECT user_id FROM dms_users
  WHERE is_active AND user_id = NULLIF(:'actor_id', '')::UUID;

  DO $$
  BEGIN
    IF NOT EXISTS (SELECT 1 FROM exempt_id_actor) THEN
      RAISE EXCEPTION 'actor_id must identify an active DMS user';
    END IF;
  END; $$;
\endif

CREATE TEMP TABLE exempt_id_plan ON COMMIT DROP AS
WITH RECURSIVE folder_paths AS (
  SELECT folder_id, name::TEXT AS folder_path, ARRAY[folder_id] AS visited
  FROM dms_folders
  WHERE parent_folder_id IS NULL
  UNION ALL
  SELECT folder.folder_id, parent.folder_path || ' / ' || folder.name,
         parent.visited || folder.folder_id
  FROM dms_folders folder
  JOIN folder_paths parent ON parent.folder_id = folder.parent_folder_id
  WHERE NOT (folder.folder_id = ANY(parent.visited))
)
SELECT doc.document_id, doc.current_version_id, doc.updated_at,
       COALESCE(NULLIF(version.file_name, ''), doc.title) AS file_name,
       COALESCE(paths.folder_path, folder.name) AS folder_path,
       doc.category, doc.document_origin, doc.original_document_id AS previous_id,
       CASE
         WHEN doc.deleted_at IS NOT NULL OR folder.deleted_at IS NOT NULL THEN 'Skipped: Recycle Bin'
         WHEN version.version_id IS NULL OR version.deleted_at IS NOT NULL THEN 'Skipped: no current file'
         WHEN EXISTS (
           SELECT 1 FROM dms_approval_documents approval
           WHERE approval.document_id = doc.document_id
             AND NOT approval.is_obsolete_request
             AND approval.status IN ('pending', 'correction_requested')
         ) THEN 'Skipped: active release approval'
         ELSE 'Ready'
       END AS result
FROM dms_documents doc
JOIN dms_folders folder ON folder.folder_id = doc.folder_id
LEFT JOIN folder_paths paths ON paths.folder_id = doc.folder_id
LEFT JOIN dms_document_versions version ON version.version_id = doc.current_version_id
WHERE NULLIF(BTRIM(doc.original_document_id), '') IS NOT NULL
  AND (LOWER(BTRIM(doc.category)) IN ('evidence', 'template', 'templates')
       OR doc.document_origin = 'External');

SELECT folder_path, file_name, category, document_origin, previous_id, document_id, result
FROM exempt_id_plan
ORDER BY result, folder_path, file_name, document_id;

SELECT result, COUNT(*) AS files
FROM exempt_id_plan GROUP BY result ORDER BY result;

\if :apply
  WITH cleared AS (
    UPDATE dms_documents doc
    SET original_document_id = NULL, updated_at = statement_timestamp()
    FROM exempt_id_plan plan
    WHERE plan.result = 'Ready'
      AND doc.document_id = plan.document_id
      AND doc.updated_at = plan.updated_at
      AND doc.original_document_id = plan.previous_id
      AND doc.deleted_at IS NULL
      AND doc.current_version_id = plan.current_version_id
      AND NOT EXISTS (
        SELECT 1 FROM dms_approval_documents approval
        WHERE approval.document_id = doc.document_id
          AND NOT approval.is_obsolete_request
          AND approval.status IN ('pending', 'correction_requested')
      )
    RETURNING doc.document_id, plan.file_name, plan.folder_path,
              plan.category, plan.document_origin, plan.previous_id
  ), logged AS (
    INSERT INTO dms_audit_trails (user_id, action, metadata)
    SELECT actor.user_id, 'DOCUMENT_ID_CLEARED',
           JSONB_BUILD_OBJECT(
             'documentId', cleared.document_id,
             'fileName', cleared.file_name,
             'filePath', cleared.folder_path || ' / ' || cleared.file_name,
             'category', cleared.category,
             'documentOrigin', cleared.document_origin,
             'source', 'clear-exempt-document-ids',
             'changes', JSONB_BUILD_OBJECT(
               'OriginalDocumentId', JSONB_BUILD_OBJECT('from', cleared.previous_id, 'to', NULL::TEXT)))
    FROM cleared CROSS JOIN exempt_id_actor actor
    RETURNING log_id
  )
  SELECT COUNT(*) AS cleared_ids,
         (SELECT COUNT(*) FROM exempt_id_plan WHERE result = 'Ready') - COUNT(*) AS skipped_after_plan
  FROM logged;

  COMMIT;
\else
  ROLLBACK;
\endif
