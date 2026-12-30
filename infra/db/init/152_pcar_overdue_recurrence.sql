BEGIN;
ALTER TABLE dms_task_escalations DROP CONSTRAINT IF EXISTS dms_task_escalations_stage_check;
ALTER TABLE dms_task_escalations ADD CONSTRAINT dms_task_escalations_stage_check
    CHECK (stage ~ '^(before_due_[1-9][0-9]{0,2}|day_3|day_1|due|overdue(_[0-9]{8})?)$');
COMMIT;
