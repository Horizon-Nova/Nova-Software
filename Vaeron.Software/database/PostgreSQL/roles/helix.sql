-- 伺服器管理帳號 helix：資料庫伺服器初始化時建的 superuser，只有安裝檔與開發資料庫的容器拿它建帳號、建庫、跑 init.sql
-- 密碼不寫在這裡：安裝檔用 initdb -U helix 與它產生的密碼檔（db.key），開發資料庫的容器用 compose.yaml 的 POSTGRES_USER、POSTGRES_PASSWORD
-- 平台與工具不用它連：程式用 helix_app（roles/helix_app.sql），表的擁有者是 helix_owner（roles/helix_owner.sql）
COMMENT ON ROLE helix IS 'HelixStudio 資料庫伺服器的管理帳號（superuser）：只給安裝檔與開發資料庫的容器建帳號、建庫、跑 init.sql；程式不用它連';
