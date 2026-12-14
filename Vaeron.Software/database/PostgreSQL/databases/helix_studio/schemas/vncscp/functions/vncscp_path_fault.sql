-- VNCSCP：遠端路徑存之前的檢查，照順序只回第一條不過的原因；過了（或空的，就是還沒填）是空值
-- 改遠端路徑、機台上的資料夾的「設成遠端路徑」都照它；D:\ 等其他磁碟的根目錄照收；最後一段看副檔名判斷是不是檔案
CREATE FUNCTION vncscp.vncscp_path_fault(raw text) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE
               WHEN a.v = '' THEN NULL
               WHEN strpos(a.v, '"') > 0 THEN '不用加引號'
               WHEN strpos(a.v, '/') > 0 THEN '用 \ 分隔，不用 /'
               WHEN a.v ~ '^[A-Za-z]:\\?$' THEN CASE WHEN a.v ~* '^c' THEN 'C:\ 是系統磁碟的根目錄，一般權限寫不進檔案；改用底下的資料夾' END
               WHEN a.v !~ '^[A-Za-z]:\\' THEN '要從磁碟代號寫起，例：C:\Helix\Foo\'
               WHEN strpos(substr(a.v, 3), '\\') > 0 THEN '有兩個 \ 連在一起'
               WHEN substr(a.v, 3) ~ '[<>|?*:]' THEN '不能有 < > | ? * :'
               WHEN right(a.v, 1) <> '\'
                    AND b.last ~* '\.(lnk|url|exe|dll|pdb|config|ini|txt|log|json|xml|csv|bat|cmd|ps1|msi|zip|7z|rar|pdf|png|jpg|jpeg|bmp|doc|docx|xls|xlsx|iwp)$'
                   THEN b.last || ' 是檔案，要填資料夾'
           END
      FROM (SELECT btrim(coalesce(raw, '')) AS v) AS a
     CROSS JOIN LATERAL (SELECT regexp_replace(regexp_replace(a.v, '\\+$', ''), '^.*\\', '') AS last) AS b
$$;

COMMENT ON FUNCTION vncscp.vncscp_path_fault(text) IS 'VNCSCP：遠端路徑為什麼不能存（照順序第一條：引號、/、不是磁碟代號開頭、兩個 \ 連在一起、< > | ? * :、最後一段是檔案、C:\ 根目錄）；能存或空的是空值';
