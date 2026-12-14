-- InSpecTool：歸檔的資料夾 {壓合 - 之前}\{料號第一字}\{料號 - 前段}-{後段第一字}；料號或壓合缺一個就是空字串
CREATE FUNCTION inspec.inspec_folder(part text, press text) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE WHEN v.p = '' OR v.s = '' THEN ''
                ELSE v.s || E'\\' || left(v.p, 1) || E'\\'
                     || inspec.inspec_safe(CASE WHEN strpos(v.p, '-') > 1 AND strpos(v.p, '-') < length(v.p)
                                             THEN left(v.p, strpos(v.p, '-') - 1) || '-' || substr(v.p, strpos(v.p, '-') + 1, 1)
                                             ELSE v.p END) END
      FROM (SELECT inspec.inspec_safe(part) AS p, inspec.inspec_safe(split_part(coalesce(press, ''), '-', 1)) AS s) AS v
$$;

COMMENT ON FUNCTION inspec.inspec_folder(text, text) IS 'InSpecTool：歸檔的資料夾 {壓合 - 之前}\{料號第一字}\{料號 - 前段}-{後段第一字}；料號或壓合缺一個就是空字串';
