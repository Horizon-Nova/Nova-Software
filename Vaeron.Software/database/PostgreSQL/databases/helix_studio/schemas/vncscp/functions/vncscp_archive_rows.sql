-- VNCSCP：過完的月份還留在 vncscp、要封存的每一列，整列寫成 JSON；封存（archive.archive_rows）照 archive 的 source 列問每一個主題自己的這一支
-- 只封存 start、send、fetch、link、term（一台開始與結束上傳、下載、連線、一行指令）與 file、put、get（那一次傳送要傳的與試過的每一個檔）；scan、machine、edit、secret、remove、path 是現在的本機資料夾與機台的設定，不封存
-- 現在的樣子還要用的先留著：vw_vncscp 的 keep 列（每一台最後一次連線與最後一次傳送、上次傳的那一批），等它不再列出才在之後的封存算進來
CREATE FUNCTION vncscp.vncscp_archive_rows() RETURNS TABLE (month date, id integer, record jsonb)
LANGUAGE sql STABLE AS $$
    SELECT date_trunc('month', t.created_at)::date, t.id, to_jsonb(t)
      FROM vncscp.vncscp AS t
     WHERE t.created_at < date_trunc('month', now())
       AND t.type IN ('start', 'file', 'send', 'put', 'fetch', 'get', 'link', 'term')
       AND NOT EXISTS (SELECT 1 FROM vncscp.vw_vncscp AS k WHERE k.type = 'keep' AND k.id = t.id)
$$;

COMMENT ON FUNCTION vncscp.vncscp_archive_rows() IS 'VNCSCP：過完的月份還留在 vncscp、現在的樣子也不再要用的開始、上傳、下載、連線、指令與傳送的檔（哪一個月、流水號、整列的 JSON），封存照它寫成檔';
