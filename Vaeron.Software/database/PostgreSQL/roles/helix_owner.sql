-- 擁有者帳號 helix_owner：helix_studio 這一庫與裡面每一個 schema、表、view、函式都是它的；備份（pg_dump）用它連。平台與工具不用它連
-- 密碼由 psql -v owner_password=… 帶進來，不寫在檔案裡：安裝檔每一台電腦產生一次，存在只有系統管理員讀得到的 owner.key；開發資料庫在 tools\Setup\compose.yaml
-- 已經有這個帳號（重裝、重建資料庫）就只換成這一次帶進來的密碼
SELECT 'CREATE ROLE helix_owner'
 WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'helix_owner') \gexec

ALTER ROLE helix_owner LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION PASSWORD :'owner_password';

COMMENT ON ROLE helix_owner IS 'HelixStudio 資料庫的擁有者：helix_studio 與裡面每一個物件都是它的，備份（pg_dump）用它連；程式不用它連';
