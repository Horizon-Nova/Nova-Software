-- VNCSCP：一個時刻寫成畫面上寫死的字（不會自己跳）：今天的寫 時:分，不是今天的照 vncscp.vncscp_when
CREATE FUNCTION vncscp.vncscp_at(at timestamp with time zone) RETURNS text
LANGUAGE sql STABLE AS $$
    SELECT CASE WHEN at IS NULL THEN '—'
                WHEN at::date = now()::date THEN to_char(at, 'HH24:MI')
                ELSE vncscp.vncscp_when(at) END
$$;

COMMENT ON FUNCTION vncscp.vncscp_at(timestamp with time zone) IS 'VNCSCP：時刻寫成今天的 HH24:MI，不是今天的照 vncscp.vncscp_when（MM-DD HH24:MI，不是今年的寫 YYYY-MM-DD）；沒有是破折號；時區照這一庫的設定';
