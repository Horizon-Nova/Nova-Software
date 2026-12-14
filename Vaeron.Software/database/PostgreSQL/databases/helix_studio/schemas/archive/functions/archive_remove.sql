-- 封存：記下一個月封存好了（archive 新增一列 month）的那一刻，請每一個主題把寫進檔的那幾列（那一列的 row_ids）移掉；檔已經寫好，紀錄留在檔裡
-- 照流水號移、不照月份移：讀 vw_archive 到寫進 month 之間，現在的樣子還要用的列可能變了，只移檔裡有的，才不會有列不在檔裡也不在資料庫
-- 不直接刪別的主題的表：呼叫那個主題自己的 {主題}.{主題}_archive_remove(流水號)；只問 source 列登記過的主題，主題名來自那一列，所以用動態 SQL
-- 掛在 archive 的觸發器上（tables/archive.sql）
CREATE FUNCTION archive.archive_remove() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
    one record;
BEGIN
    FOR one IN
        SELECT w.key AS table_name, array_agg(e.value::integer) AS ids
          FROM jsonb_each(coalesce(NEW.row_ids, '{}'::jsonb)) AS w
         CROSS JOIN LATERAL jsonb_array_elements_text(w.value) AS e
         WHERE EXISTS (SELECT 1 FROM archive.archive AS s WHERE s.type = 'source' AND s.table_name = w.key)
         GROUP BY w.key
    LOOP
        EXECUTE format('SELECT %I.%I($1)', one.table_name, one.table_name || '_archive_remove')
        USING one.ids;
    END LOOP;

    RETURN NULL;
END
$$;

COMMENT ON FUNCTION archive.archive_remove() IS '封存：一個月封存好了，請每一個主題移掉寫進檔的那幾列（row_ids），照各主題的 {主題}_archive_remove(流水號)（archive 新增 month 列時的觸發器）';
