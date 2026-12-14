-- 日誌：一個動作花了多久寫成字（一分鐘內一位小數的秒，一小時內分秒，再長寫時分）
CREATE FUNCTION event_log.event_log_took(seconds numeric) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE WHEN seconds IS NULL THEN NULL
                WHEN seconds < 60 THEN to_char(greatest(seconds, 0), 'FM9990.0') || ' 秒'
                WHEN seconds < 3600 THEN floor(seconds / 60) || ' 分 ' || floor(seconds)::bigint % 60 || ' 秒'
                ELSE floor(seconds / 3600) || ' 時 ' || floor(seconds / 60)::bigint % 60 || ' 分' END
$$;

COMMENT ON FUNCTION event_log.event_log_took(numeric) IS '日誌：一個動作花了多久（秒）寫成字；空值是空的';
