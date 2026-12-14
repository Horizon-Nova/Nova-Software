-- VNCSCP：過完的月份還留在 vncscp、要封存的每一列，整列寫成 JSON；封存（archive.archive_rows）照 archive 的 source 列問每一個主題自己的這一支
-- 只封存 start、send、test（一台開始送或測、送完或測完）與 put（那一次送出的每一個檔）；scan、file、machine、edit、secret、remove、path 是現在的來源與機台的設定，不封存
-- 現在的樣子還要用的先留著：vw_vncscp 的 keep 列（每一台最後一次的結果、最後一次成功、換過遠端路徑之後最後一次送達與動到檔案的那一次、最後一批與上次送的那一批），等它不再列出才在之後的封存算進來
CREATE FUNCTION vncscp.vncscp_archive_rows() RETURNS TABLE (month date, id integer, record jsonb)
LANGUAGE sql STABLE AS $$
    SELECT date_trunc('month', t.created_at)::date, t.id, to_jsonb(t)
      FROM vncscp.vncscp AS t
     WHERE t.created_at < date_trunc('month', now())
       AND t.type IN ('start', 'send', 'test', 'put')
       AND NOT EXISTS (SELECT 1 FROM vncscp.vw_vncscp AS k WHERE k.type = 'keep' AND k.id = t.id)
$$;

COMMENT ON FUNCTION vncscp.vncscp_archive_rows() IS 'VNCSCP：過完的月份還留在 vncscp、現在的樣子也不再要用的開始、送出、測試與送出的檔（哪一個月、流水號、整列的 JSON），封存照它寫成檔';
