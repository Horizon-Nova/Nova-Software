-- InSpecTool：前後的空白（空格、Tab、換行）去掉；畫面上打的字、條碼的每一段、路徑都先過它
CREATE FUNCTION inspec.inspec_trim(value text) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT regexp_replace(coalesce(value, ''), '^\s+|\s+$', '', 'g')
$$;

COMMENT ON FUNCTION inspec.inspec_trim(text) IS 'InSpecTool：前後的空白（空格、Tab、換行）去掉；null 是空字串';
