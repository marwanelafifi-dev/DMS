ALTER TABLE dms_audit_cycles
  ADD COLUMN IF NOT EXISTS evidence_id_year INTEGER;

-- Existing cycles use their reporting/end year. This makes a cycle spanning
-- December 2026 through February 2027 produce 2027 evidence IDs.
UPDATE dms_audit_cycles
SET evidence_id_year = EXTRACT(YEAR FROM end_date)::INTEGER
WHERE evidence_id_year IS NULL;

ALTER TABLE dms_audit_cycles
  ALTER COLUMN evidence_id_year SET NOT NULL;

ALTER TABLE dms_audit_cycles
  DROP CONSTRAINT IF EXISTS ck_dms_audit_cycles_evidence_id_year;

ALTER TABLE dms_audit_cycles
  ADD CONSTRAINT ck_dms_audit_cycles_evidence_id_year
  CHECK (evidence_id_year BETWEEN 2000 AND 9999);
