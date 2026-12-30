BEGIN;
ALTER TABLE dms_tasks
    ADD COLUMN IF NOT EXISTS source_type text,
    ADD COLUMN IF NOT EXISTS source_reference text,
    ADD COLUMN IF NOT EXISTS department_folder_id uuid,
    ADD COLUMN IF NOT EXISTS similar_elsewhere boolean,
    ADD COLUMN IF NOT EXISTS similar_where text,
    ADD COLUMN IF NOT EXISTS risk_update text,
    ADD COLUMN IF NOT EXISTS risk_reference text,
    ADD COLUMN IF NOT EXISTS qms_change_needed boolean,
    ADD COLUMN IF NOT EXISTS qms_change_reference text,
    ADD COLUMN IF NOT EXISTS submitted_by_id uuid,
    ADD COLUMN IF NOT EXISTS submitted_at timestamptz,
    ADD COLUMN IF NOT EXISTS cancel_reason text,
    ADD COLUMN IF NOT EXISTS cancelled_by_id uuid,
    ADD COLUMN IF NOT EXISTS cancelled_at timestamptz;
ALTER TABLE dms_page_access_roles ADD COLUMN IF NOT EXISTS can_cancel_pcars boolean NOT NULL DEFAULT false;
UPDATE dms_page_access_roles SET can_cancel_pcars = true WHERE role IN ('Quality','Full Access');
UPDATE dms_tasks t SET source_type = CASE WHEN a.audit_type = 'management_review' THEN 'management_review' ELSE 'audit' END
FROM dms_audit_records a WHERE t.task_type='pcar' AND t.audit_record_id=a.audit_record_id AND t.source_type IS NULL;
WITH submissions AS (
    SELECT DISTINCT ON (metadata->>'TaskId') metadata->>'TaskId' AS id, user_id, created_at
    FROM dms_audit_trails WHERE action='PCAR_SUBMITTED'
    ORDER BY metadata->>'TaskId', created_at DESC
)
UPDATE dms_tasks t SET submitted_at=s.created_at, submitted_by_id=s.user_id
FROM submissions s WHERE t.task_type='pcar' AND t.task_id::text=s.id AND t.submitted_at IS NULL;
COMMIT;
