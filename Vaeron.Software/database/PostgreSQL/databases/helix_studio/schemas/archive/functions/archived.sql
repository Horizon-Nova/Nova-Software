-- 封存：這一次查詢交進來的、某一個主題已封存的列（平台讀封存檔，在同一個交易裡用 set_config('archive.主題', 那幾列的 JSON 陣列, true) 交給資料庫）
-- 讀紀錄的 vw_ 照這個把封存的列接回原本的表，還在自己表裡的由那一支 vw_ 自己排掉（這裡不讀別的主題的表）：
--   SELECT * FROM jsonb_populate_recordset(NULL::主題.主題, archive.archived('主題')) AS a WHERE NOT EXISTS (SELECT 1 FROM 主題.主題 AS t WHERE t.id = a.id)
-- 同一個流水號只回一次：同一個月可能有好幾個檔（現在的樣子還要用的列晚一點才封存進 YYYY-MM-2.json.gz）；沒交就是空陣列
CREATE FUNCTION archive.archived(table_name text) RETURNS jsonb
LANGUAGE sql STABLE AS $$
    SELECT coalesce(jsonb_agg(x.r ORDER BY x.id), '[]'::jsonb)
      FROM (SELECT DISTINCT ON ((r ->> 'id')::integer) (r ->> 'id')::integer AS id, r
              FROM jsonb_array_elements(coalesce(nullif(current_setting('archive.' || table_name, true), '')::jsonb, '[]'::jsonb)) AS r
             ORDER BY (r ->> 'id')::integer) AS x
$$;

COMMENT ON FUNCTION archive.archived(text) IS '封存：這一次查詢交進來的、某一個主題已封存的列（JSON 陣列，欄名照資料表），同一個流水號只回一次；還在資料庫裡的由讀它的 vw_ 自己排掉；沒交就是空陣列';
