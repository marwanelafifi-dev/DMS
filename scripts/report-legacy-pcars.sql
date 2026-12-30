WITH findings AS (
    SELECT t.finding_number, t.task_id, t.status,
           NOT EXISTS (SELECT 1 FROM dms_task_attachments a WHERE a.task_id = t.task_id) AS missing_evidence,
           (SELECT l.user_id FROM dms_audit_trails l
            WHERE l.action = 'PCAR_SUBMITTED' AND l.metadata->>'TaskId' = t.task_id::text
            ORDER BY l.created_at DESC LIMIT 1) IS NULL AS missing_submitter_history
    FROM dms_tasks t
    WHERE t.task_type = 'pcar' AND t.status IN ('submitted', 'in_progress')
)
SELECT * FROM findings
WHERE status = 'in_progress' OR missing_evidence OR missing_submitter_history
ORDER BY finding_number, task_id;
