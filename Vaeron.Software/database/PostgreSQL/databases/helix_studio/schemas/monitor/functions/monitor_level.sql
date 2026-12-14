-- 軟體監控：Windows 優先順序類別值寫成工作管理員「設定優先順序」上的字
CREATE FUNCTION monitor.monitor_level(priority integer) RETURNS character varying(5)
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE priority
               WHEN 256 THEN '即時'
               WHEN 128 THEN '高'
               WHEN 32768 THEN '在標準以上'
               WHEN 32 THEN '標準'
               WHEN 16384 THEN '在標準以下'
               WHEN 64 THEN '低'
           END::character varying(5)
$$;

COMMENT ON FUNCTION monitor.monitor_level(integer) IS '軟體監控：Windows 優先順序類別值（256、128、32768、32、16384、64）寫成工作管理員的字（即時、高、在標準以上、標準、在標準以下、低）；其他值是空的';
