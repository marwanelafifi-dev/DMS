-- Migration 142: optional executive sign-off after Quality's final review.
-- Quality chooses per document whether to release immediately or route it to
-- VP Approval. Existing documents retain their current route unchanged.
ALTER TABLE dms_page_access_roles
    ADD COLUMN IF NOT EXISTS can_view_vp_approval_stage BOOLEAN NOT NULL DEFAULT false;

ALTER TABLE dms_approval_documents
    ADD COLUMN IF NOT EXISTS vp_notes TEXT;

-- Full Access remains the break-glass operational role. VP is deliberately
-- not seeded: administrators create the VP role and grant only this stage,
-- Approve, Reject, and the required page/folder access.
UPDATE dms_page_access_roles
SET can_view_vp_approval_stage = true
WHERE role = 'Full Access';
