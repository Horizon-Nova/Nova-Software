-- VNCSCP：一個時刻寫成畫面上的字：今年的寫 月-日 時:分，不是今年的寫 年-月-日；沒有是破折號
CREATE FUNCTION vncscp.vncscp_when(at timestamp with time zone) RETURNS text
LANGUAGE sql STABLE AS $$
    SELECT CASE WHEN at IS NULL THEN '—'
                WHEN date_part('year', at) = date_part('year', now()) THEN to_char(at, 'MM-DD HH24:MI')
                ELSE to_char(at, 'YYYY-MM-DD') END
$$;

COMMENT ON FUNCTION vncscp.vncscp_when(timestamp with time zone) IS 'VNCSCP：時刻寫成 MM-DD HH24:MI（今年）或 YYYY-MM-DD（不是今年），沒有是破折號；時區照這一庫的設定';
