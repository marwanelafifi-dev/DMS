ALTER TABLE dms_documents
    ADD COLUMN IF NOT EXISTS document_origin VARCHAR(8) NOT NULL DEFAULT 'Internal'
    CHECK (document_origin IN ('Internal', 'External'));
