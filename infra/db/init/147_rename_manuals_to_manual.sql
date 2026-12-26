BEGIN;

-- Keep the existing Manual option if present, otherwise reuse the Manuals option.
WITH preferred AS (
    SELECT item_id
    FROM dms_dropdown_items
    WHERE list_key = 'category' AND LOWER(label) IN ('manual', 'manuals')
    ORDER BY (label = 'Manual') DESC, (LOWER(label) = 'manual') DESC, sort_order, item_id
    LIMIT 1
)
DELETE FROM dms_dropdown_items
WHERE list_key = 'category' AND LOWER(label) IN ('manual', 'manuals')
  AND item_id <> (SELECT item_id FROM preferred);

UPDATE dms_dropdown_items
SET label = 'Manual'
WHERE list_key = 'category' AND LOWER(label) IN ('manual', 'manuals') AND label <> 'Manual';

INSERT INTO dms_dropdown_items (list_key, label, sort_order)
SELECT 'category', 'Manual', COALESCE(MAX(sort_order), 0) + 1
FROM dms_dropdown_items
WHERE list_key = 'category'
HAVING COUNT(*) FILTER (WHERE label = 'Manual') = 0
ON CONFLICT (list_key, label) DO NOTHING;

UPDATE dms_documents
SET category = 'Manual'
WHERE LOWER(category) IN ('manual', 'manuals') AND category <> 'Manual';

COMMIT;
