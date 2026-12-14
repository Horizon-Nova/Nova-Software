-- HelixStudio 這一庫：庫本身、擁有者、時區、誰連得進來；每個主題的 schema 在 schemas\{主題}\{主題}.sql
-- 安裝檔重建時先刪掉舊的庫再跑 init.sql，開發資料庫的容器第一次啟動時沒有這一庫：都在這裡建；已經有就只把擁有者換成 helix_owner
SELECT 'CREATE DATABASE helix_studio OWNER helix_owner'
 WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = 'helix_studio') \gexec

ALTER DATABASE helix_studio OWNER TO helix_owner;

-- 格式化時刻用的時區：跟這台電腦一樣（台北），不是容器預設的 UTC
ALTER DATABASE helix_studio SET timezone TO 'Asia/Taipei';

-- 連得進來的只有擁有者與程式帳號
REVOKE ALL ON DATABASE helix_studio FROM PUBLIC;
GRANT CONNECT, TEMPORARY ON DATABASE helix_studio TO helix_app;

\connect helix_studio

-- public 這個 schema 不放東西，誰都不能在裡面建
REVOKE CREATE ON SCHEMA public FROM PUBLIC;

-- 接下來建的每一個 schema、表、view、函式，擁有者都是 helix_owner（跑 init.sql 的 helix 是 superuser，可以換成它）
SET ROLE helix_owner;
