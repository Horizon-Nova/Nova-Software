-- 封存：每一個要封存的主題（archive 的 source 列）過完的月份還留在資料庫的每一列，整列寫成 JSON；vw_archive 照它組出一個月一份的封存檔內容
-- 哪幾種列要封存、現在的樣子還要用哪幾列先留著，由那個主題自己決定：問它的 {主題}.{主題}_archive_rows()，這裡不讀別的主題的表
-- 主題名來自 source 那一列（表與函式都放在跟它同名的 schema），所以用動態 SQL
CREATE FUNCTION archive.archive_rows() RETURNS TABLE (table_name character varying, month date, id integer, record jsonb)
LANGUAGE plpgsql STABLE AS $$
DECLARE
    one record;
BEGIN
    FOR one IN
        SELECT DISTINCT s.table_name
          FROM archive.archive AS s
         WHERE s.type = 'source'
         ORDER BY s.table_name
    LOOP
        RETURN QUERY EXECUTE format(
            'SELECT %L::character varying, r.month, r.id, r.record FROM %I.%I() AS r',
            one.table_name, one.table_name, one.table_name || '_archive_rows');
    END LOOP;
END
$$;

COMMENT ON FUNCTION archive.archive_rows() IS '封存：每一個主題過完的月份還留在資料庫、現在的樣子也不再要用的每一列（主題、哪一個月、流水號、整列的 JSON），照各主題的 {主題}_archive_rows()';
