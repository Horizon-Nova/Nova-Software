-- VNCSCP：封存把一個月寫成檔之後，請這個主題移掉寫進檔的那幾列（archive.archive_remove 照 month 列的 row_ids 呼叫它）
CREATE FUNCTION vncscp.vncscp_archive_remove(ids integer[]) RETURNS void
LANGUAGE sql AS $$
    DELETE FROM vncscp.vncscp AS t WHERE t.id = ANY (ids)
$$;

COMMENT ON FUNCTION vncscp.vncscp_archive_remove(integer[]) IS 'VNCSCP：封存寫好一個月的檔之後，移掉寫進檔的那幾列（流水號）';
