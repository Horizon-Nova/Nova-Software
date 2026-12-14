-- InSpecTool：兩段路徑接起來（Path.Combine）：空的那一段跳過，中間只留一個 \
CREATE FUNCTION inspec.inspec_join(head text, tail text) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE WHEN coalesce(head, '') = '' THEN coalesce(tail, '')
                WHEN coalesce(tail, '') = '' THEN head
                ELSE regexp_replace(head, '[\\/]+$', '') || E'\\' || regexp_replace(tail, '^[\\/]+', '') END
$$;

COMMENT ON FUNCTION inspec.inspec_join(text, text) IS 'InSpecTool：兩段路徑接起來，空的那一段跳過，中間只留一個反斜線';
