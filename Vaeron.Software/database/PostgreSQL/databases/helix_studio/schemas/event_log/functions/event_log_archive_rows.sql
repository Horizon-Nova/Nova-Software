-- 日誌：過完的月份還留在 event_log 的每一列，整列寫成 JSON；封存（archive.archive_rows）照 archive 的 source 列問每一個主題自己的這一支，日誌每一種列都是歷史，整張表都封存
CREATE FUNCTION event_log.event_log_archive_rows() RETURNS TABLE (month date, id integer, record jsonb)
LANGUAGE sql STABLE AS $$
    SELECT date_trunc('month', t.created_at)::date, t.id, to_jsonb(t)
      FROM event_log.event_log AS t
     WHERE t.created_at < date_trunc('month', now())
$$;

COMMENT ON FUNCTION event_log.event_log_archive_rows() IS '日誌：過完的月份還留在 event_log 的每一列（哪一個月、流水號、整列的 JSON），封存照它寫成檔';
