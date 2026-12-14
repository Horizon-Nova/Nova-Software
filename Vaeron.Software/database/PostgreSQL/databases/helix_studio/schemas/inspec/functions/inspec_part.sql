-- InSpecTool：整理過的料號：轉大寫，最後一個 - 之後只留開頭的連續字母（AB1-C45 → AB1-C）；最後一個 - 之後不是字母開頭就只轉大寫
-- 掃條碼帶出的第一欄（料號）與找量測程式用的第二個字都照它
CREATE FUNCTION inspec.inspec_part(value text) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE WHEN upper(coalesce(value, '')) ~ '-[[:alpha:]][^-]*$'
                THEN regexp_replace(upper(value), '^(.*-)([[:alpha:]]+).*$', '\1\2')
                ELSE upper(coalesce(value, '')) END
$$;

COMMENT ON FUNCTION inspec.inspec_part(text) IS 'InSpecTool：整理過的料號：轉大寫，最後一個 - 之後只留開頭的連續字母（AB1-C45 → AB1-C）';
