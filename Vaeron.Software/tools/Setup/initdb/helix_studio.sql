-- 開發資料庫的容器第一次啟動（資料夾是空的）時跑這一支：容器的 docker-entrypoint-initdb.d 只會照檔案跑 psql，帶不了 -v，
-- 擁有者與程式帳號的密碼從 compose.yaml 的環境變數讀進來，再照 database\PostgreSQL\init.sql 建（跟安裝檔是同一份 init.sql）
\getenv owner_password HELIX_OWNER_PASSWORD
\getenv app_password HELIX_APP_PASSWORD
\i /database/init.sql
