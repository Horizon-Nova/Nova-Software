-- InSpecTool：InSpec 寫出的一筆裡，某個提示的回答：一行以 Tab 分格（每格去掉前後空白與引號），提示文字（不分大小寫）那一格往後第二格；第一個有回答的算數；提示是空的、沒有回答是 NULL
-- 直接用一個正規式找（提示的特殊字元先跳脫），不把整段拆成一格一格：最近執行每一列的每一個欄位都要算一次
CREATE FUNCTION inspec.inspec_answer(export text, prompt text) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT m[1]
      FROM regexp_matches(coalesce(export, ''),
                          '(?:^|\t)[ "]*' || regexp_replace(btrim(coalesce(prompt, '')), '([\\^$.|?*+()\[\]{}])', '\\\1', 'g') || '[ "]*\t[^\t]*\t[ "]*([^\t]*?)[ "\r]*(?=\t|$)',
                          'gni') AS m
     WHERE btrim(coalesce(prompt, '')) <> ''
       AND m[1] <> ''
     LIMIT 1
$$;

COMMENT ON FUNCTION inspec.inspec_answer(text, text) IS 'InSpecTool：InSpec 寫出的一筆裡某個提示的回答（提示那一格往後第二格）；提示是空的、沒有回答是 NULL';
