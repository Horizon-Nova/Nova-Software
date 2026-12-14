-- InSpecTool：過完的月份還留在 inspec、要封存的每一列，整列寫成 JSON；封存（archive.archive_rows）照 archive 的 source 列問每一個主題自己的這一支
-- 只封存紀錄（每一次執行與它的收尾、InSpec 寫出的每一筆與歸檔的事）；設定、欄位、掃搜尋資料夾的不封存（現在的設定、欄位、量測程式從它們算）
-- 現在的樣子還要用的先留著：vw_inspec 的 keep 列（等著在歸檔視窗處理的每一筆寫入、還沒收尾的每一次執行，與它們那一次執行、指向它們的事），等它不再列出才在之後的封存算進來
CREATE FUNCTION inspec.inspec_archive_rows() RETURNS TABLE (month date, id integer, record jsonb)
LANGUAGE sql STABLE AS $$
    SELECT date_trunc('month', t.created_at)::date, t.id, to_jsonb(t)
      FROM inspec.inspec AS t
     WHERE t.created_at < date_trunc('month', now())
       AND t.type IN ('run', 'absent', 'prompt', 'alert', 'finish', 'stop', 'abort', 'lost', 'write', 'part', 'path', 'pick', 'skip', 'archive', 'miss')
       AND NOT EXISTS (SELECT 1 FROM inspec.vw_inspec AS k WHERE k.type = 'keep' AND k.id = t.id)
$$;

COMMENT ON FUNCTION inspec.inspec_archive_rows() IS 'InSpecTool：過完的月份還留在 inspec、現在的樣子也不再要用的紀錄（哪一個月、流水號、整列的 JSON），封存照它寫成檔';
