-- Run with psql -v ON_ERROR_STOP=1. Default is a preview (ROLLBACK).
-- To apply: also pass -v apply=true -v actor_id=<active DMS user UUID>.
-- Requires migrations 140 and 141. Never edits physical files or UUID links.
\if :{?apply}
\else
  \set apply false
\endif

BEGIN;
\if :apply
  -- Serialize against live allocations; hold the document lock through audit.
  LOCK TABLE dms_evidence_id_sequences IN EXCLUSIVE MODE;
  LOCK TABLE dms_documents IN SHARE ROW EXCLUSIVE MODE;
  CREATE TEMP TABLE evidence_id_actor AS
    SELECT user_id FROM dms_users WHERE user_id = :'actor_id'::UUID AND is_active;
  DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM evidence_id_actor) THEN
      RAISE EXCEPTION 'actor_id must identify an active DMS user';
    END IF;
  END $$;
\endif

-- Inventory every evidence folder and its descendants, including legacy and
-- empty folders. Only the controlled Procedures tree qualifies for renumbering.
CREATE TEMP TABLE evidence_folder_inventory ON COMMIT DROP AS
WITH RECURSIVE paths AS (
  SELECT folder_id, parent_folder_id, ARRAY[name::TEXT] AS names,
         ARRAY[folder_id] AS visited,
         LOWER(TRIM(name)) IN ('evidence', 'evidences') AS is_evidence
  FROM dms_folders WHERE parent_folder_id IS NULL
  UNION ALL
  SELECT child.folder_id, child.parent_folder_id, paths.names || child.name::TEXT,
         paths.visited || child.folder_id,
         paths.is_evidence OR LOWER(TRIM(child.name)) IN ('evidence', 'evidences')
  FROM dms_folders child JOIN paths ON paths.folder_id = child.parent_folder_id
  WHERE NOT child.folder_id = ANY(paths.visited)
)
SELECT folder_id, ARRAY_TO_STRING(names, ' / ') AS folder_path,
       LOWER(names[1]) = 'corporate' AND LOWER(names[2]) = 'qms'
         AND LOWER(names[3]) = 'procedures'
         AND NOT EXISTS (SELECT 1 FROM UNNEST(names) n WHERE LOWER(n) = 'old dms')
         AS controlled,
       CASE WHEN EXISTS (SELECT 1 FROM UNNEST(names) n WHERE LOWER(n) = 'iso 27001')
         THEN 'ISO 27001:2022' ELSE 'ISO 9001:2015' END AS folder_standard
FROM paths WHERE is_evidence;

SELECT folders.folder_path, COUNT(doc.document_id) AS saved_evidence_files,
       CASE WHEN folders.controlled THEN folders.folder_standard
            ELSE 'Outside controlled Procedures scope (inventory only)' END AS scope
FROM evidence_folder_inventory folders
LEFT JOIN dms_documents doc ON doc.folder_id = folders.folder_id AND doc.deleted_at IS NULL
GROUP BY folders.folder_path, folders.controlled, folders.folder_standard
ORDER BY folders.folder_path;

CREATE TEMP TABLE evidence_id_inventory ON COMMIT DROP AS
WITH candidates AS (
  SELECT document_id, audit_cycle_id FROM dms_evidence_version_cycle_assignments
  UNION
  SELECT a.document_id, a.audit_cycle_id FROM dms_evidence_cycle_assignments a
  WHERE NOT EXISTS (SELECT 1 FROM dms_evidence_version_cycle_assignments v WHERE v.document_id = a.document_id)
  UNION
  SELECT l.evidence_document_id, l.audit_cycle_id FROM dms_evidence_links l
  WHERE l.audit_cycle_id IS NOT NULL
    AND NOT EXISTS (SELECT 1 FROM dms_evidence_version_cycle_assignments v WHERE v.document_id = l.evidence_document_id)
    AND NOT EXISTS (SELECT 1 FROM dms_evidence_cycle_assignments a WHERE a.document_id = l.evidence_document_id)
), cycle_groups AS (
  SELECT c.document_id, COUNT(DISTINCT (cycle.standard, cycle.evidence_id_year)) AS cycle_group_count,
         MIN(cycle.standard) AS standard, MIN(cycle.evidence_id_year) AS evidence_id_year
  FROM candidates c JOIN dms_audit_cycles cycle USING (audit_cycle_id)
  GROUP BY c.document_id
)
SELECT doc.document_id, doc.original_document_id AS previous_id,
       COALESCE(NULLIF(version.file_name, ''), doc.title) AS file_name,
       folders.folder_path, doc.created_at, cycles.standard, cycles.evidence_id_year,
       CASE
         WHEN NOT COALESCE(folders.controlled, false) THEN 'Review: outside controlled Procedures tree'
         WHEN version.version_id IS NULL OR version.deleted_at IS NOT NULL THEN 'Review: no uploaded version'
         WHEN cycles.cycle_group_count IS NULL THEN 'Review: audit cycle missing'
         WHEN cycles.cycle_group_count <> 1 THEN 'Review: multiple ISO standards or reporting years'
         WHEN cycles.standard <> folders.folder_standard THEN 'Review: cycle standard differs from folder'
         WHEN doc.original_document_id ~* (
           '^SWS-E[0-9]{3,}-' || RIGHT(cycles.evidence_id_year::TEXT, 2) || '-' ||
           CASE cycles.standard WHEN 'ISO 9001:2015' THEN '9001' ELSE '27001' END || '$'
         ) THEN 'Already numbered'
         ELSE 'Ready'
       END AS result
FROM dms_documents doc
JOIN evidence_folder_inventory folders USING (folder_id)
LEFT JOIN dms_document_versions version ON version.version_id = doc.current_version_id
LEFT JOIN cycle_groups cycles ON cycles.document_id = doc.document_id
WHERE doc.deleted_at IS NULL;

CREATE TEMP TABLE evidence_id_plan ON COMMIT DROP AS
WITH starting_numbers AS (
  SELECT inventory.standard, inventory.evidence_id_year,
         GREATEST(COALESCE(counter.last_value, 0), COALESCE((
           SELECT MAX(SUBSTRING(LOWER(d.original_document_id) FROM '^sws-e([0-9]+)-')::INTEGER)
           FROM dms_documents d WHERE d.original_document_id ~* (
             '^SWS-E[0-9]{3,}-' || RIGHT(inventory.evidence_id_year::TEXT, 2) || '-' ||
             CASE inventory.standard WHEN 'ISO 9001:2015' THEN '9001' ELSE '27001' END || '$'
           )
         ), 0)) AS last_value
  FROM (SELECT DISTINCT standard, evidence_id_year FROM evidence_id_inventory WHERE result = 'Ready') inventory
  LEFT JOIN dms_evidence_id_sequences counter USING (standard, evidence_id_year)
), numbered AS (
  SELECT inventory.*, starting.last_value + ROW_NUMBER() OVER (
    PARTITION BY inventory.standard, inventory.evidence_id_year ORDER BY inventory.created_at, inventory.document_id
  ) AS next_number
  FROM evidence_id_inventory inventory
  JOIN starting_numbers starting USING (standard, evidence_id_year)
  WHERE inventory.result = 'Ready'
)
SELECT numbered.*,
       'SWS-E' || LPAD(next_number::TEXT, GREATEST(3, LENGTH(next_number::TEXT)), '0') || '-' ||
       RIGHT(evidence_id_year::TEXT, 2) || '-' ||
       CASE standard WHEN 'ISO 9001:2015' THEN '9001' ELSE '27001' END AS new_id
FROM numbered;

SELECT inventory.folder_path, inventory.file_name, inventory.previous_id,
       plan.new_id, inventory.standard, inventory.evidence_id_year, inventory.result
FROM evidence_id_inventory inventory LEFT JOIN evidence_id_plan plan USING (document_id)
ORDER BY inventory.folder_path, inventory.created_at, inventory.document_id;
SELECT result, COUNT(*) AS files FROM evidence_id_inventory GROUP BY result ORDER BY result;

\if :apply
  DO $$ BEGIN
    IF EXISTS (SELECT 1 FROM evidence_id_plan WHERE next_number > 9999) THEN
      RAISE EXCEPTION 'Evidence ID sequence exceeds 9999; no changes applied';
    END IF;
  END $$;

  INSERT INTO dms_evidence_id_sequences (standard, evidence_id_year, last_value, updated_at)
  SELECT standard, evidence_id_year, MAX(next_number)::INTEGER, now()
  FROM evidence_id_plan GROUP BY standard, evidence_id_year
  ON CONFLICT (standard, evidence_id_year) DO UPDATE
    SET last_value = GREATEST(dms_evidence_id_sequences.last_value, EXCLUDED.last_value), updated_at = now();

  UPDATE dms_documents doc SET original_document_id = plan.new_id, updated_at = now()
  FROM evidence_id_plan plan WHERE doc.document_id = plan.document_id;

  INSERT INTO dms_audit_trails (log_id, user_id, action, metadata, created_at)
  SELECT gen_random_uuid(), actor.user_id, 'DOCUMENT_ID_CHANGED',
         JSONB_BUILD_OBJECT('documentId', plan.document_id, 'fileName', plan.file_name,
           'folderPath', plan.folder_path, 'source', 'renumber-evidence-ids',
           'changes', JSONB_BUILD_OBJECT('OriginalDocumentId',
             JSONB_BUILD_OBJECT('from', plan.previous_id, 'to', plan.new_id))), now()
  FROM evidence_id_plan plan CROSS JOIN evidence_id_actor actor;
  COMMIT;
\else
  ROLLBACK;
\endif
