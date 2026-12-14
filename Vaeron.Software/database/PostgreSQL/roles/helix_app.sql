-- 程式帳號 helix_app：平台與工具連資料庫用的帳號；不是 superuser，也不是表的擁有者，只拿得到每一個表、view 檔裡 GRANT 給它的權限，每一張表的列級安全（RLS）都管得到它
-- 密碼由 psql -v app_password=… 帶進來，不寫在檔案裡：安裝檔每一台電腦產生一次，存在只有系統管理員讀得到的 app.key，再寫進平台的連線設定（平台第一次開起來就鎖進保險箱）；開發資料庫在 tools\Setup\compose.yaml
-- 已經有這個帳號（重裝、重建資料庫）就只換成這一次帶進來的密碼
SELECT 'CREATE ROLE helix_app'
 WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'helix_app') \gexec

ALTER ROLE helix_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION PASSWORD :'app_password';

COMMENT ON ROLE helix_app IS 'HelixStudio 平台與工具連資料庫用的帳號：不是 superuser、不是表的擁有者，只有表與 view 給它的權限；每一次連上先 set_config(''app.account_id'', '''', false)';
