INSERT INTO dms_dropdown_items (list_key, label, sort_order)
SELECT 'category', 'Evidence', COALESCE(MAX(sort_order), 0) + 1
FROM dms_dropdown_items
WHERE list_key = 'category'
HAVING COUNT(*) FILTER (WHERE LOWER(label) = 'evidence') = 0
ON CONFLICT (list_key, label) DO NOTHING;
