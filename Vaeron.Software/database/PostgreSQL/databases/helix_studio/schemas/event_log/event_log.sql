-- 日誌：不屬於任何一個主題的事（安裝檔的每一步、使用者的一個動作、沒被接住的錯誤、畫面沒有回應）
CREATE SCHEMA event_log;

COMMENT ON SCHEMA event_log IS '日誌：不屬於任何一個主題的事（安裝檔的每一步、使用者的一個動作、沒被接住的錯誤、畫面沒有回應）';

-- 程式帳號看得到這個 schema 裡的東西；每一個表、view 自己再給權限
GRANT USAGE ON SCHEMA event_log TO helix_app;
