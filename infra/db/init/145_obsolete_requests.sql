ALTER TABLE dms_approval_documents
    ADD COLUMN IF NOT EXISTS is_obsolete_request boolean NOT NULL DEFAULT false;
