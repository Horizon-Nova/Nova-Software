-- InSpecTool：量測的設定、欄位、量測程式、每一次執行與歸檔
CREATE SCHEMA inspec;

COMMENT ON SCHEMA inspec IS 'InSpecTool：量測的設定、欄位、量測程式、每一次執行與歸檔';

-- 程式帳號看得到這個 schema 裡的東西；每一個表、view 自己再給權限
GRANT USAGE ON SCHEMA inspec TO helix_app;
