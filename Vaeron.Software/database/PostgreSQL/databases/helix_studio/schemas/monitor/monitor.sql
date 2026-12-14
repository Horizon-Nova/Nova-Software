-- 軟體監控：專注、沒有回應、表格版面
CREATE SCHEMA monitor;

COMMENT ON SCHEMA monitor IS '軟體監控：專注、沒有回應、表格版面';

-- 程式帳號看得到這個 schema 裡的東西；每一個表、view 自己再給權限
GRANT USAGE ON SCHEMA monitor TO helix_app;
