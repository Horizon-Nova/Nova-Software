-- VNCSCP：位元組寫成 KB，一位小數、千分位
CREATE FUNCTION vncscp.vncscp_kb(bytes bigint) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT to_char(coalesce(bytes, 0) / 1024.0, 'FM999,999,999,990.0')
$$;

COMMENT ON FUNCTION vncscp.vncscp_kb(bigint) IS 'VNCSCP：位元組寫成 KB，一位小數、千分位；空值當作 0';
