-- InSpecTool：掃了一次搜尋資料夾：記一列 scan；掃到的量測程式只記新的（vw_inspec 現在沒有這個路徑、或修改時刻不一樣的），vw_inspec 現在有、這一次沒掃到的記一列 gone；回 scan 那一列的編號
-- files 是 [{"Path": 完整路徑, "Size": 位元組數, "At": 修改時刻}, …]；比對照 vw_inspec 現在的量測程式，規則只在這裡與 view
-- 用 plpgsql：函式在表與 view 之前建，裡面讀的 inspec.inspec、inspec.vw_inspec 等到呼叫時才找
CREATE FUNCTION inspec.inspec_scan(root text, files jsonb) RETURNS integer
LANGUAGE plpgsql AS $$
DECLARE
    scan_id integer;
BEGIN
    INSERT INTO inspec.inspec (type, path) VALUES ('scan', nullif(btrim(coalesce(root, '')), '')) RETURNING id INTO scan_id;

    WITH held AS (
        SELECT v.path, v.file_at FROM inspec.vw_inspec AS v WHERE v.type = 'program'
    ),
    seen AS (
        SELECT f ->> 'Path' AS path, (f ->> 'Size')::numeric AS size, (f ->> 'At')::timestamp with time zone AS file_at
          FROM jsonb_array_elements(coalesce(files, '[]'::jsonb)) AS f
    )
    INSERT INTO inspec.inspec (type, ref_id, path, number, file_at)
    SELECT 'program', scan_id, n.path, n.size, n.file_at
      FROM seen AS n
     WHERE NOT EXISTS (SELECT 1 FROM held AS h WHERE h.path = n.path AND h.file_at = n.file_at)
    UNION ALL
    SELECT 'gone', scan_id, h.path, NULL, NULL
      FROM held AS h
     WHERE NOT EXISTS (SELECT 1 FROM seen AS n WHERE n.path = h.path);

    RETURN scan_id;
END
$$;

COMMENT ON FUNCTION inspec.inspec_scan(text, jsonb) IS 'InSpecTool：掃了一次搜尋資料夾：記一列 scan，只記新的或改過的量測程式（program），不見了的記 gone；回 scan 的編號';
