-- VNCSCP：名稱太長從中間截，留住後面 4 成（副檔名）；放得下照原樣
CREATE FUNCTION vncscp.vncscp_mid(name text, max integer) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE WHEN length(name) <= max THEN name
                ELSE left(name, max - floor(max * 0.4)::integer - 1) || '…' || right(name, floor(max * 0.4)::integer) END
$$;

COMMENT ON FUNCTION vncscp.vncscp_mid(text, integer) IS 'VNCSCP：名稱超過 max 個字時從中間截成 max 個字（前面、…、後面 4 成）；放得下照原樣';
