SET check_function_bodies = false;
-- HelixStudio 資料庫結構唯一的入口：只寫執行順序；用 superuser 跑，兩個帳號的密碼用 -v 帶進來（不寫在任何檔案裡）：
--   psql -U helix -d postgres -v owner_password=… -v app_password=… -f init.sql
-- 順序：帳號 → 庫 → schema → 排序規則 → 函式 → 表 → view（被別支用到的排前面）→ 建好就要有的資料
-- 安裝檔照它建表（密碼每台電腦產生一次）；開發資料庫的容器第一次啟動時由 tools\Setup\initdb 帶著 compose.yaml 的密碼跑它；資料庫壞掉時也用它恢復
\set ON_ERROR_STOP on
SET client_encoding TO 'UTF8';

\ir roles/helix.sql
\ir roles/helix_owner.sql
\ir roles/helix_app.sql

\ir databases/helix_studio/helix_studio.sql
-- \connect 換了連線：函式用到的表、view 還沒建也要建得起來
SET check_function_bodies = false;
SET client_encoding TO 'UTF8';

-- view 用查詢的人自己的權限讀表（security_invoker）要 PostgreSQL 15 起；Win7 與 32 位元版帶的是 10，那幾版的 view 照擁有者的權限讀（每一列都是空帳號，看到的一樣）
SELECT current_setting('server_version_num')::integer >= 150000 AS invoker \gset

\ir databases/helix_studio/schemas/archive/archive.sql
\ir databases/helix_studio/schemas/catalog/catalog.sql
\ir databases/helix_studio/schemas/event_log/event_log.sql
\ir databases/helix_studio/schemas/inspec/inspec.sql
\ir databases/helix_studio/schemas/monitor/monitor.sql
\ir databases/helix_studio/schemas/setting/setting.sql
\ir databases/helix_studio/schemas/vncscp/vncscp.sql

\ir databases/helix_studio/schemas/vncscp/collations/vncscp_name.sql

\ir databases/helix_studio/schemas/vncscp/functions/vncscp_when.sql
\ir databases/helix_studio/schemas/vncscp/functions/vncscp_kb.sql
\ir databases/helix_studio/schemas/vncscp/functions/vncscp_at.sql
\ir databases/helix_studio/schemas/vncscp/functions/vncscp_mid.sql
\ir databases/helix_studio/schemas/vncscp/functions/vncscp_path_fault.sql
\ir databases/helix_studio/schemas/vncscp/functions/vncscp_note.sql
\ir databases/helix_studio/schemas/inspec/functions/inspec_safe.sql
\ir databases/helix_studio/schemas/inspec/functions/inspec_join.sql
\ir databases/helix_studio/schemas/inspec/functions/inspec_folder.sql
\ir databases/helix_studio/schemas/inspec/functions/inspec_overlong.sql
\ir databases/helix_studio/schemas/inspec/functions/inspec_answer.sql
\ir databases/helix_studio/schemas/inspec/functions/inspec_value.sql
\ir databases/helix_studio/schemas/inspec/functions/inspec_scan.sql
\ir databases/helix_studio/schemas/inspec/functions/inspec_archive_rows.sql
\ir databases/helix_studio/schemas/inspec/functions/inspec_archive_remove.sql
\ir databases/helix_studio/schemas/vncscp/functions/vncscp_archive_rows.sql
\ir databases/helix_studio/schemas/vncscp/functions/vncscp_archive_remove.sql
\ir databases/helix_studio/schemas/event_log/functions/event_log_archive_rows.sql
\ir databases/helix_studio/schemas/event_log/functions/event_log_archive_remove.sql
\ir databases/helix_studio/schemas/archive/functions/archived.sql
\ir databases/helix_studio/schemas/archive/functions/archive_rows.sql
\ir databases/helix_studio/schemas/archive/functions/archive_remove.sql
\ir databases/helix_studio/schemas/event_log/functions/event_log_took.sql
\ir databases/helix_studio/schemas/monitor/functions/monitor_level.sql

\ir databases/helix_studio/schemas/catalog/tables/catalog.sql
\ir databases/helix_studio/schemas/setting/tables/setting.sql
\ir databases/helix_studio/schemas/event_log/tables/event_log.sql
\ir databases/helix_studio/schemas/inspec/tables/inspec.sql
\ir databases/helix_studio/schemas/vncscp/tables/vncscp.sql
\ir databases/helix_studio/schemas/monitor/tables/monitor.sql
\ir databases/helix_studio/schemas/archive/tables/archive.sql

\ir databases/helix_studio/schemas/catalog/views/vw_catalog.sql
\ir databases/helix_studio/schemas/archive/views/vw_archive.sql
\ir databases/helix_studio/schemas/setting/views/vw_setting.sql
\ir databases/helix_studio/schemas/event_log/views/vw_event_log.sql
\ir databases/helix_studio/schemas/inspec/views/vw_inspec.sql
\ir databases/helix_studio/schemas/vncscp/views/vw_vncscp.sql
\ir databases/helix_studio/schemas/monitor/views/vw_monitor.sql

\ir databases/helix_studio/schemas/setting/seed/setting.sql
\ir databases/helix_studio/schemas/inspec/seed/inspec.sql
\ir databases/helix_studio/schemas/monitor/seed/monitor.sql
\ir databases/helix_studio/schemas/archive/seed/archive.sql
