-- 平台設定：每一項的值、建議值、工具設定的解鎖與鎖定、表格版面
CREATE SCHEMA setting;

COMMENT ON SCHEMA setting IS '平台設定：每一項的值、建議值、工具設定的解鎖與鎖定、表格版面';

-- 程式帳號看得到這個 schema 裡的東西；每一個表、view 自己再給權限
GRANT USAGE ON SCHEMA setting TO helix_app;
