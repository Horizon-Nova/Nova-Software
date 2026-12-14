-- 工具目錄：這台電腦對工具做過的每一件事（匯入、移除、自動啟動、金鑰、開啟、搜尋）
CREATE SCHEMA catalog;

COMMENT ON SCHEMA catalog IS '工具目錄：這台電腦對工具做過的每一件事（匯入、移除、自動啟動、金鑰、開啟、搜尋）';

-- 程式帳號看得到這個 schema 裡的東西；每一個表、view 自己再給權限
GRANT USAGE ON SCHEMA catalog TO helix_app;
