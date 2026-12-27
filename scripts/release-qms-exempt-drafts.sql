-- Scope: Corporate / QMS and its descendants. Preview by default.
-- Apply with -v apply=true -v actor_id=<active DMS user UUID>.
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
  CREATE TEMP TABLE qms_release_actor ON COMMIT DROP AS
  SELECT user_id FROM dms_users
  WHERE is_active AND user_id = NULLIF(:'actor_id', '')::UUID;

  DO $$
  BEGIN
    IF NOT EXISTS (SELECT 1 FROM qms_release_actor) THEN
      RAISE EXCEPTION 'actor_id must identify an active DMS user';
    END IF;
  END; $$;

  -- Build and apply one consistent plan. Abort rather than wait behind live edits.
  SET LOCAL lock_timeout = '5s';
  LOCK TABLE dms_folders IN SHARE MODE;
  LOCK TABLE dms_documents, dms_document_versions, dms_approval_documents IN SHARE ROW EXCLUSIVE MODE;
\endif

CREATE TEMP TABLE qms_release_plan ON COMMIT DROP AS
WITH RECURSIVE qms_paths AS (
  SELECT qms.folder_id, corporate.name::TEXT || ' / ' || qms.name AS folder_path,
         ARRAY[qms.folder_id] AS visited,
         (corporate.deleted_at IS NOT NULL OR qms.deleted_at IS NOT NULL) AS is_deleted
  FROM dms_folders qms
  JOIN dms_folders corporate ON corporate.folder_id = qms.parent_folder_id
  WHERE corporate.parent_folder_id IS NULL AND corporate.name = 'Corporate' AND qms.name = 'QMS'
  UNION ALL
  SELECT folder.folder_id, parent.folder_path || ' / ' || folder.name,
         parent.visited || folder.folder_id,
         parent.is_deleted OR folder.deleted_at IS NOT NULL
  FROM dms_folders folder
  JOIN qms_paths parent ON parent.folder_id = folder.parent_folder_id
  WHERE NOT (folder.folder_id = ANY(parent.visited))
)
SELECT doc.document_id, doc.current_version_id, doc.category, doc.document_origin,
       doc.original_document_id AS doc_id, paths.folder_path,
       COALESCE(NULLIF(version.file_name, ''), doc.title) AS file_name,
       version.status AS version_status,
       CASE
         WHEN doc.deleted_at IS NOT NULL OR paths.is_deleted THEN 'Skipped: Recycle Bin'
         WHEN version.version_id IS NULL OR version.deleted_at IS NOT NULL THEN 'Skipped: no current file'
         WHEN version.is_checked_out THEN 'Skipped: checked out'
         WHEN EXISTS (
           SELECT 1 FROM dms_approval_documents approval
           WHERE approval.document_id = doc.document_id
             AND approval.status IN ('pending', 'correction_requested')
         ) THEN 'Skipped: active approval'
         WHEN version.status NOT IN ('draft', 'released') THEN 'Skipped: current version requires review'
         ELSE 'Ready'
       END AS result
FROM dms_documents doc
JOIN qms_paths paths ON paths.folder_id = doc.folder_id
LEFT JOIN dms_document_versions version ON version.version_id = doc.current_version_id
  AND version.document_id = doc.document_id
WHERE doc.status = 'draft'
  AND (LOWER(BTRIM(doc.category)) IN ('evidence', 'template', 'templates')
       OR doc.document_origin = 'External');

SELECT folder_path, file_name, category, document_origin, doc_id, version_status, result
FROM qms_release_plan ORDER BY result, folder_path, file_name, document_id;

SELECT result, COUNT(*) AS files
FROM qms_release_plan GROUP BY result ORDER BY result;

\if :apply
  CREATE TEMP TABLE qms_release_result (
    planned BIGINT, released_versions BIGINT, released_documents BIGINT, audit_entries BIGINT
  ) ON COMMIT DROP;

  WITH ready AS (
    SELECT * FROM qms_release_plan WHERE result = 'Ready'
  ), released_versions AS (
    UPDATE dms_document_versions version
    SET status = 'released',
        approved_at = COALESCE(version.approved_at, statement_timestamp()),
        updated_at = statement_timestamp()
    FROM ready
    WHERE version.version_id = ready.current_version_id
      AND version.document_id = ready.document_id
    RETURNING version.version_id, version.document_id
  ), released_documents AS (
    UPDATE dms_documents doc
    SET status = 'released', updated_at = statement_timestamp()
    FROM released_versions version
    WHERE doc.document_id = version.document_id AND doc.current_version_id = version.version_id
    RETURNING doc.document_id
  ), logged AS (
    INSERT INTO dms_audit_trails (user_id, action, metadata)
    SELECT actor.user_id, 'DOCUMENT_RELEASED_DIRECTLY',
           JSONB_BUILD_OBJECT(
             'documentId', ready.document_id,
             'versionId', ready.current_version_id,
             'filePath', ready.folder_path || ' / ' || ready.file_name,
             'category', ready.category,
             'documentOrigin', ready.document_origin,
             'source', 'release-qms-exempt-drafts',
             'changes', JSONB_BUILD_OBJECT('Status', JSONB_BUILD_OBJECT('from', 'draft', 'to', 'released')))
    FROM released_documents doc
    JOIN ready ON ready.document_id = doc.document_id
    CROSS JOIN qms_release_actor actor
    RETURNING log_id
  )
  INSERT INTO qms_release_result
  SELECT (SELECT COUNT(*) FROM ready),
         (SELECT COUNT(*) FROM released_versions),
         (SELECT COUNT(*) FROM released_documents),
         (SELECT COUNT(*) FROM logged);

  DO $$
  BEGIN
    IF EXISTS (
      SELECT 1 FROM qms_release_result
      WHERE planned <> released_documents OR planned <> released_versions OR planned <> audit_entries
    ) THEN
      RAISE EXCEPTION 'Release counts differ from the plan. The transaction will roll back.';
    END IF;
  END; $$;

  SELECT * FROM qms_release_result;
  COMMIT;
\else
  ROLLBACK;
\endif
