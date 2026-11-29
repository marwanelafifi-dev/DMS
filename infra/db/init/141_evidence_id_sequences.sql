-- Evidence counters are independent of the monthly SWS document counters.
-- The existing monthly table deliberately accepts only four-digit YYMM keys.
-- IDs: SWS-E001-27-9001, SWS-E002-27-9001, SWS-E001-27-27001.
CREATE TABLE IF NOT EXISTS dms_evidence_id_sequences (
    standard VARCHAR(32) NOT NULL CHECK (standard IN ('ISO 9001:2015', 'ISO 27001:2022')),
    evidence_id_year INTEGER NOT NULL CHECK (evidence_id_year BETWEEN 2000 AND 9999),
    last_value INTEGER NOT NULL CHECK (last_value >= 0),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (standard, evidence_id_year)
);
