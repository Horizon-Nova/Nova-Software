-- InSpecTool：一筆結果裡某一個欄位的值：InSpec 寫出的內容裡那個提示的回答；沒有就用按下執行時記下的值，再沒有就用寫入當下量測頁填的值；都沒有是空字串
CREATE FUNCTION inspec.inspec_value(export text, prompt text, name text, run_fields jsonb, write_fields jsonb) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT coalesce(inspec.inspec_answer(export, prompt), nullif(run_fields ->> name, ''), nullif(write_fields ->> name, ''), '')
$$;

COMMENT ON FUNCTION inspec.inspec_value(text, text, text, jsonb, jsonb) IS 'InSpecTool：一筆結果裡某一個欄位的值（回答 → 按下執行時的值 → 寫入當下量測頁的值）';
