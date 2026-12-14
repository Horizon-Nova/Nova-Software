-- 工具目錄這個主題讀的每一樣東西：工具目錄、側欄、狀態列、指令面板、開工具、啟用工具，與別的主題要的（設定的使用紀錄、日誌的每一件事）；同一主題的不同東西用 type 區分
-- 過濾、計數、先後、格式化、選中哪一支、指令面板各組誰在前與命中的字都在這裡做完；先後一律照 sort
-- 畫面上打的字與選中的那一支資料庫看不到：平台查之前在同一個交易裡用 set_config('catalog.ask', JSON, true) 交進來，沒交就是沒打字、沒選
--   {"word": "inspec", "pick": "InSpecTool"}
-- 別的主題只讀這一支，不讀 catalog 表：設定讀 rail、named（使用紀錄、有設定畫面的工具、當時的工具名稱），日誌讀 total、named、deed（匯出檔頭、當時的工具名稱、對著工具做的每一件事）
CREATE VIEW catalog.vw_catalog AS
WITH ask AS (
    -- 交進來的：打的字（去頭尾空白、比對不分大小寫）、選中的那一支
    SELECT lower(btrim(coalesce(a ->> 'word', ''))) AS word,
           coalesce(a ->> 'pick', '') AS pick
      FROM (SELECT coalesce(nullif(current_setting('catalog.ask', true), '')::jsonb, '{}'::jsonb) AS a) AS one),
imported AS (
    -- 每一個代碼最新的那一次匯入
    SELECT DISTINCT ON (i.tool_no) i.*
      FROM catalog.catalog AS i
     WHERE i.type = 'import'
     ORDER BY i.tool_no, i.created_at DESC, i.id DESC),
installed AS (
    -- 還裝著的：最新那一次匯入之後沒有移除；第一次匯入的那一列是側欄、指令面板的先後
    SELECT i.*,
           (SELECT min(f.id) FROM catalog.catalog AS f WHERE f.type = 'import' AND f.tool_no = i.tool_no) AS first_id
      FROM imported AS i
     WHERE NOT EXISTS (SELECT 1 FROM catalog.catalog AS r
                        WHERE r.type = 'remove' AND r.tool_no = i.tool_no
                          AND (r.created_at, r.id) > (i.created_at, i.id))),
tools AS (
    -- 每一支裝著的工具，帶最新那一把金鑰、第一次啟用、最新那一次切的自動啟動、開過幾次與最後一次
    SELECT t.*,
           k.code AS key_code,
           k.expires_at AS key_expires,
           (SELECT min(one.created_at) FROM catalog.catalog AS one WHERE one.type = 'key' AND one.tool_no = t.tool_no) AS activated_at,
           coalesce(a.autostart, false) AS autostart_on,
           u.opens,
           u.last_open
      FROM installed AS t
      LEFT JOIN LATERAL (
            SELECT one.code, one.expires_at
              FROM catalog.catalog AS one
             WHERE one.type = 'key' AND one.tool_no = t.tool_no
             ORDER BY one.created_at DESC, one.id DESC
             LIMIT 1) AS k ON true
      LEFT JOIN LATERAL (
            SELECT one.autostart
              FROM catalog.catalog AS one
             WHERE one.type = 'autostart' AND one.tool_no = t.tool_no
             ORDER BY one.created_at DESC, one.id DESC
             LIMIT 1) AS a ON true
      LEFT JOIN LATERAL (
            SELECT count(*) AS opens, max(one.created_at) AS last_open
              FROM catalog.catalog AS one
             WHERE one.type = 'open' AND one.tool_no = t.tool_no) AS u ON true),
found AS (
    -- 工具目錄的清單：名稱、維護團隊、說明裡有打的字（沒打字是每一支），最近開過的在前（沒開過的照開過幾次、再照名稱）
    SELECT t.*,
           row_number() OVER (ORDER BY t.last_open DESC NULLS LAST, t.opens DESC, t.name) AS at
      FROM tools AS t
     CROSS JOIN ask AS q
     WHERE q.word = ''
        OR strpos(lower(coalesce(t.name, '')), q.word) > 0
        OR strpos(lower(coalesce(t.vendor, '')), q.word) > 0
        OR strpos(lower(coalesce(t.description, '')), q.word) > 0),
picked AS (
    -- 選中的那一支：選過的還在清單裡就是它，不在了就落到清單第一支
    SELECT coalesce((SELECT f.tool_no FROM found AS f CROSS JOIN ask AS q WHERE f.tool_no = q.pick),
                    (SELECT f.tool_no FROM found AS f ORDER BY f.at LIMIT 1)) AS tool_no),
recent AS (
    -- 搜尋過的字：每一個字對到名稱裡有它的第一支工具（照匯入的先後），同一支工具只留最近的那一次，對不到工具的字不列
    SELECT DISTINCT ON (h.tool_no) h.tool_no, h.name, h.icon, h.vendor, h.description, s.at
      FROM (SELECT one.term, max(one.created_at) AS at
              FROM catalog.catalog AS one
             WHERE one.type = 'search'
             GROUP BY one.term) AS s
     CROSS JOIN LATERAL (
            SELECT t.tool_no, t.name, t.icon, t.vendor, t.description
              FROM tools AS t
             WHERE strpos(lower(t.name), lower(s.term)) > 0
             ORDER BY t.first_id
             LIMIT 1) AS h
     ORDER BY h.tool_no, s.at DESC),
palette AS (
    -- 指令面板的每一列：最近使用、動作、工具三組；工具的說明跟著它，搜尋也比對說明
    SELECT 'recent'::character varying(7) AS group_key, 0 AS group_order,
           r.name::character varying(50) AS label, r.vendor::character varying(50) AS hint, r.icon, r.tool_no,
           NULL::character varying(8) AS action,
           r.description::character varying(500) AS description,
           row_number() OVER (ORDER BY r.at DESC) AS at
      FROM recent AS r
    UNION ALL
    SELECT 'action', 1, a.label, a.hint, a.icon, NULL, a.action, NULL, a.at
      FROM (VALUES ('catalog'::character varying(8), '工具目錄'::character varying(50),
                    ('看全部 ' || (SELECT count(*) FROM tools) || ' 支工具')::character varying(50), 'layout-grid'::character varying(50), 1::bigint),
                   ('settings', '開啟設定', '開機啟動、工具套件、現場操作', 'settings', 2)) AS a(action, label, hint, icon, at)
    UNION ALL
    SELECT 'tool', 2, t.name, t.vendor, t.icon, t.tool_no, NULL, t.description, row_number() OVER (ORDER BY t.first_id)
      FROM tools AS t),
matched AS (
    -- 每一列打中了沒有（名稱、第二行、說明裡有打的字；沒打字是每一列）、名稱裡從第幾個字打中（沒打中是 0）、這一組本來有幾列
    SELECT p.*,
           q.word,
           count(*) OVER (PARTITION BY p.group_key) AS group_total,
           (q.word = ''
             OR strpos(lower(coalesce(p.label, '')), q.word) > 0
             OR strpos(lower(coalesce(p.hint, '')), q.word) > 0
             OR strpos(lower(coalesce(p.description, '')), q.word) > 0) AS hit_any,
           CASE WHEN q.word = '' THEN 0 ELSE strpos(lower(coalesce(p.label, '')), q.word) END AS hit_at
      FROM palette AS p
     CROSS JOIN ask AS q),
groups AS (
    -- 有打中的每一組：打中幾列除以本來有幾列，比例高的在前，一樣就照組的先後（最近使用、動作、工具）；一列都沒打中的那一組不列
    SELECT m.group_key, m.group_order, max(m.group_total) AS group_total,
           row_number() OVER (ORDER BY count(*)::numeric / max(m.group_total) DESC, m.group_order) AS rank
      FROM matched AS m
     WHERE m.hit_any
     GROUP BY m.group_key, m.group_order),
shown AS (
    -- 指令面板上列出的每一列：照組的先後、組裡的先後，按得下去的第幾列從 0 起算
    SELECT m.*,
           g.rank,
           (row_number() OVER (ORDER BY g.rank, m.at) - 1)::integer AS seat
      FROM matched AS m
      JOIN groups AS g ON g.group_key = m.group_key
     WHERE m.hit_any),
deeds AS (
    -- 對著工具做的每一件事（匯入、移除、啟用、開啟）：名稱、版本取那一刻裝著的那一次匯入；日誌讀它
    SELECT c.*,
           coalesce(n.name, c.tool_no)::character varying(255) AS tool_name,
           n.version AS tool_version
      FROM catalog.catalog AS c
      LEFT JOIN LATERAL (
            SELECT one.name, one.version
              FROM catalog.catalog AS one
             WHERE one.type = 'import' AND one.tool_no = c.tool_no AND (one.created_at, one.id) <= (c.created_at, c.id)
             ORDER BY one.created_at DESC, one.id DESC
             LIMIT 1) AS n ON true
     WHERE c.type IN ('import', 'remove', 'key', 'open'))
SELECT 'total'::character varying(9) AS type,
       NULL::integer AS id,
       (SELECT p.tool_no FROM picked AS p)::character varying(255) AS tool_no,
       NULL::character varying(50) AS name,
       NULL::character varying(50) AS icon,
       NULL::character varying(50) AS vendor,
       NULL::character varying(500) AS description,
       NULL::character varying(24) AS version_text,
       NULL::character varying(10) AS imported_text,
       NULL::character varying(16) AS size_text,
       NULL::character varying(200)[] AS capabilities,
       NULL::character varying(200)[] AS permissions,
       NULL::character varying(255) AS entry,
       NULL::character varying(1023) AS class,
       NULL::character varying(1023) AS settings,
       NULL::character varying(32767) AS home,
       NULL::text AS code,
       NULL::boolean AS openable,
       NULL::boolean AS autostart,
       NULL::character varying(16) AS last_open_text,
       NULL::integer AS opens,
       NULL::character varying(10) AS expires_text,
       NULL::character varying(16) AS activated_text,
       NULL::timestamp with time zone AS last_open_at,
       NULL::boolean AS chosen,
       (SELECT (f.at - 1)::integer FROM found AS f JOIN picked AS p ON p.tool_no = f.tool_no)::integer AS seat,
       (SELECT count(*) FROM tools)::integer AS tool_count,
       (SELECT count(*) FROM found)::integer AS shown_count,
       (SELECT count(*) FROM shown)::integer AS palette_count,
       NOT EXISTS (SELECT 1 FROM tools)::boolean AS empty,
       EXISTS (SELECT 1 FROM tools) AND NOT EXISTS (SELECT 1 FROM found)::boolean AS missed,
       coalesce((SELECT to_char(max(t.created_at), 'YYYY-MM-DD HH24:MI') FROM tools AS t), '—')::character varying(16) AS sync_text,
       coalesce((SELECT string_agg(t.name || ' ' || t.version || CASE WHEN t.key_code IS NULL THEN '（尚未啟用）' ELSE '' END, '、' ORDER BY t.first_id) FROM tools AS t), '—')::text AS tools_text,
       NULL::text AS ver,
       NULL::text AS date,
       NULL::text AS note,
       NULL::text AS image,
       NULL::integer AS step_no,
       NULL::character varying(7) AS group_key,
       NULL::integer AS group_order,
       NULL::integer AS group_total,
       NULL::character varying(50) AS label,
       NULL::character varying(50) AS pre,
       NULL::character varying(50) AS hit,
       NULL::character varying(50) AS post,
       NULL::character varying(500) AS hint,
       NULL::character varying(8) AS action,
       NULL::character varying(9) AS event_type,
       NULL::integer AS start_id,
       NULL::character varying(256) AS account,
       NULL::character varying(2047) AS function_name,
       NULL::text AS message,
       NULL::timestamp with time zone AS created_at,
       0::bigint AS sort
UNION ALL
SELECT 'tool',
       t.id,
       t.tool_no,
       t.name,
       t.icon,
       t.vendor,
       t.description,
       ('v' || t.version)::character varying(24),
       to_char(t.created_at, 'YYYY-MM-DD')::character varying(10),
       (CASE WHEN t.bytes < 1024 THEN t.bytes || ' B'
             WHEN t.bytes < 1048576 THEN to_char(t.bytes / 1024.0, 'FM999990.0') || ' KB'
             ELSE to_char(t.bytes / 1048576.0, 'FM999990.0') || ' MB' END)::character varying(16),
       coalesce(t.capabilities, '{}'),
       coalesce(t.permissions, '{}'),
       t.entry,
       t.class,
       t.settings,
       t.home,
       t.key_code,
       (t.key_expires IS NOT NULL AND current_date <= t.key_expires),
       t.autostart_on,
       coalesce(to_char(t.last_open, 'YYYY-MM-DD HH24:MI'), '—')::character varying(16),
       t.opens::integer,
       (CASE WHEN t.key_expires IS NULL THEN '尚未啟用' ELSE to_char(t.key_expires, 'YYYY-MM-DD') END)::character varying(10),
       coalesce(to_char(t.activated_at, 'YYYY-MM-DD HH24:MI'), '—')::character varying(16),
       t.last_open,
       t.tool_no = (SELECT p.tool_no FROM picked AS p),
       (t.at - 1)::integer,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL,
       t.at
  FROM found AS t
UNION ALL
SELECT 'rail',
       t.id,
       t.tool_no,
       t.name,
       t.icon,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       t.entry,
       NULL,
       t.settings,
       t.home,
       t.key_code,
       NULL, NULL,
       coalesce(to_char(t.last_open, 'YYYY-MM-DD HH24:MI'), '—')::character varying(16),
       t.opens::integer,
       (CASE WHEN t.key_expires IS NULL THEN '尚未啟用' ELSE to_char(t.key_expires, 'YYYY-MM-DD') END)::character varying(10),
       coalesce(to_char(t.activated_at, 'YYYY-MM-DD HH24:MI'), '—')::character varying(16),
       t.last_open,
       t.tool_no = (SELECT q.pick FROM ask AS q),
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL,
       row_number() OVER (ORDER BY t.first_id)
  FROM tools AS t
UNION ALL
SELECT 'autostart',
       t.id,
       t.tool_no,
       t.name,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       t.entry,
       NULL, NULL,
       t.home,
       t.key_code,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       row_number() OVER (ORDER BY t.first_id)
  FROM tools AS t
 WHERE t.autostart_on AND t.key_expires IS NOT NULL AND current_date <= t.key_expires
UNION ALL
SELECT 'change',
       NULL,
       t.tool_no,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL,
       c.item ->> 'ver',
       c.item ->> 'date',
       c.item ->> 'note',
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL,
       c.at
  FROM tools AS t
 CROSS JOIN LATERAL jsonb_array_elements(coalesce(t.changelog, '[]')) WITH ORDINALITY AS c(item, at)
UNION ALL
SELECT 'step',
       NULL,
       t.tool_no,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       g.item ->> 'text',
       CASE WHEN coalesce(g.item ->> 'image', '') = '' THEN NULL ELSE t.home || chr(92) || replace(g.item ->> 'image', '/', chr(92)) END,
       g.at::integer,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL,
       g.at
  FROM tools AS t
 CROSS JOIN LATERAL jsonb_array_elements(coalesce(t.guide, '[]')) WITH ORDINALITY AS g(item, at)
UNION ALL
SELECT 'group',
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL,
       g.group_key,
       g.group_order,
       g.group_total::integer,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       (g.rank * 1000)::bigint
  FROM groups AS g
UNION ALL
SELECT 'palette',
       NULL,
       s.tool_no,
       NULL,
       s.icon,
       NULL,
       s.description,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL,
       s.seat,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       s.group_key,
       s.group_order,
       s.group_total::integer,
       s.label,
       (CASE WHEN s.hit_at > 0 THEN substr(s.label, 1, s.hit_at - 1) ELSE s.label END)::character varying(50),
       (CASE WHEN s.hit_at > 0 THEN substr(s.label, s.hit_at, length(s.word)) ELSE '' END)::character varying(50),
       (CASE WHEN s.hit_at > 0 THEN substr(s.label, s.hit_at + length(s.word)) ELSE '' END)::character varying(50),
       (CASE WHEN s.word <> '' AND s.hit_at = 0 AND strpos(lower(coalesce(s.hint, '')), s.word) = 0 AND coalesce(s.description, '') <> ''
             THEN s.description ELSE s.hint END)::character varying(500),
       s.action,
       NULL, NULL, NULL, NULL, NULL, NULL,
       (s.rank * 1000 + s.at)::bigint
  FROM shown AS s
UNION ALL
SELECT 'named',
       i.id,
       i.tool_no,
       i.name,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       i.created_at,
       i.id
  FROM catalog.catalog AS i
 WHERE i.type = 'import'
UNION ALL
SELECT 'deed',
       d.id,
       d.tool_no,
       d.tool_name::character varying(50),
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       d.type,
       d.start_id,
       d.account,
       ('CatalogLogic.' || CASE d.type WHEN 'import' THEN 'Import' WHEN 'remove' THEN 'Remove' WHEN 'key' THEN 'Activate' ELSE 'Open' END)::character varying(2047),
       CASE d.type
            WHEN 'import' THEN '匯入 ' || d.name || ' ' || d.version
            WHEN 'remove' THEN '移除 ' || d.tool_name
            WHEN 'key' THEN '貼上工具金鑰，啟用 ' || d.tool_name || '（到期 ' || to_char(d.expires_at, 'YYYY-MM-DD') || '）'
            ELSE '開啟 ' || d.tool_name || coalesce(' ' || d.tool_version, '') END,
       d.created_at,
       d.id
  FROM deeds AS d
 ORDER BY type, sort;

\if :invoker
-- 用查詢的人自己的權限讀表（列級安全照查詢的人算）；PostgreSQL 15 之前沒有這個選項
ALTER VIEW catalog.vw_catalog SET (security_invoker = true);
\endif

-- 程式帳號（helix_app）讀這一支
GRANT SELECT ON catalog.vw_catalog TO helix_app;

COMMENT ON VIEW catalog.vw_catalog IS '工具目錄：total 一列是工具總數、這一次搜到幾支、指令面板列出幾列、最後一次匯入、匯出檔頭的工具；tool 搜到的一支工具一列，最近開過的在前（沒開過的照開過幾次、再照名稱）；rail 裝著的每一支（側欄的一格、設定的使用紀錄與工具設定），照第一次匯入的先後，不看打的字；autostart 開平台時要自動啟動的一支；change 一則更新日誌，新到舊；step 操作說明的一步；group 指令面板有打中的一組，打中的比例高的在前；palette 指令面板打中的一列；named 一次匯入時的名稱（別的主題查當時的工具名稱）；deed 對著工具做的一件事（日誌）。打的字與選中的那一支由平台在同一個交易裡用 set_config(''catalog.ask'', …, true) 交進來';

COMMENT ON COLUMN catalog.vw_catalog.type IS 'total＝總數；tool＝搜到的一支工具；rail＝裝著的一支（側欄、設定）；autostart＝要自動啟動的一支；change＝一則更新日誌；step＝操作說明的一步；group＝指令面板的一組；palette＝指令面板的一列；named＝一次匯入時的名稱；deed＝對著工具做的一件事';

COMMENT ON COLUMN catalog.vw_catalog.id IS '[tool][rail][autostart] 裝著的那一次匯入的流水號；[named] 那一次匯入的流水號；[deed] catalog 那一列的流水號';

COMMENT ON COLUMN catalog.vw_catalog.tool_no IS '[tool][rail][autostart][change][step][named][deed] 工具代碼；[palette] 按下去開的那一支工具，動作是空的；[total] 工具目錄選中的那一支（交進來的還在清單裡就是它，不在了是清單第一支；清單是空的是空值）';

COMMENT ON COLUMN catalog.vw_catalog.name IS '[tool][rail][autostart] 工具名稱；[named] 那一次匯入時的名稱；[deed] 那一刻裝著的名稱，還沒匯入過是工具代碼';

COMMENT ON COLUMN catalog.vw_catalog.icon IS '[tool][rail][palette] lucide 的圖示名稱';

COMMENT ON COLUMN catalog.vw_catalog.vendor IS '[tool] 維護團隊';

COMMENT ON COLUMN catalog.vw_catalog.description IS '[tool] 說明；[palette] 那一支工具的說明，動作那幾列是空的';

COMMENT ON COLUMN catalog.vw_catalog.version_text IS '[tool] 版本，前面加 v';

COMMENT ON COLUMN catalog.vw_catalog.imported_text IS '[tool] 匯入這一版的日期 YYYY-MM-DD';

COMMENT ON COLUMN catalog.vw_catalog.size_text IS '[tool] 套件大小：B、KB、MB，一位小數';

COMMENT ON COLUMN catalog.vw_catalog.capabilities IS '[tool] 這支工具會做的事；套件沒帶是空陣列';

COMMENT ON COLUMN catalog.vw_catalog.permissions IS '[tool] 會用到的權限；套件沒帶是空陣列';

COMMENT ON COLUMN catalog.vw_catalog.entry IS '[tool][rail][autostart] 要載入的組件檔名';

COMMENT ON COLUMN catalog.vw_catalog.class IS '[tool] 畫面的型別全名';

COMMENT ON COLUMN catalog.vw_catalog.settings IS '[tool][rail] 設定畫面的型別全名；空的就是沒有設定';

COMMENT ON COLUMN catalog.vw_catalog.home IS '[tool][rail][autostart] 裝著的那一版的檔案在哪一個資料夾';

COMMENT ON COLUMN catalog.vw_catalog.code IS '[tool][rail][autostart] 最新那一把工具金鑰；沒啟用過是空的。開工具時重驗簽章與這台電腦';

COMMENT ON COLUMN catalog.vw_catalog.openable IS '[tool] 開得了：有工具金鑰，而且今天還沒過它的到期日（當天仍可用）';

COMMENT ON COLUMN catalog.vw_catalog.autostart IS '[tool] 自動啟動：最新那一次切的值；沒切過是 false';

COMMENT ON COLUMN catalog.vw_catalog.last_open_text IS '[tool][rail] 最後一次開啟 YYYY-MM-DD HH24:MI；沒開過是破折號';

COMMENT ON COLUMN catalog.vw_catalog.opens IS '[tool][rail] 開過幾次';

COMMENT ON COLUMN catalog.vw_catalog.expires_text IS '[tool][rail] 工具金鑰到期日 YYYY-MM-DD，完全免費的也照寫 9999-01-01；還沒貼過金鑰寫尚未啟用';

COMMENT ON COLUMN catalog.vw_catalog.activated_text IS '[tool][rail] 第一次啟用（第一把金鑰）的時刻 YYYY-MM-DD HH24:MI；沒啟用過是破折號';

COMMENT ON COLUMN catalog.vw_catalog.last_open_at IS '[tool][rail] 最後一次開啟的時刻；沒開過是空值（設定的使用紀錄照它排）';

COMMENT ON COLUMN catalog.vw_catalog.chosen IS '[tool] 選中的那一支：交進來選中的還在這一次搜到的清單裡就是它，不在了是清單第一支；[rail] 側欄落在這一格：代碼就是交進來的 pick（外框交的是現在那一頁）';

COMMENT ON COLUMN catalog.vw_catalog.seat IS '[tool] 清單上的第幾列，從 0 起算；[total] 選中那一支在清單上的第幾列（清單是空的是空值）；[palette] 按得下去的第幾列，從 0 起算（上下鍵照它停）';

COMMENT ON COLUMN catalog.vw_catalog.tool_count IS '[total] 裝著的工具支數';

COMMENT ON COLUMN catalog.vw_catalog.shown_count IS '[total] 這一次搜到幾支（工具目錄的清單）';

COMMENT ON COLUMN catalog.vw_catalog.palette_count IS '[total] 指令面板這一次列出幾列';

COMMENT ON COLUMN catalog.vw_catalog.empty IS '[total] 一支工具都還沒有：工具目錄寫第一次使用的那一段';

COMMENT ON COLUMN catalog.vw_catalog.missed IS '[total] 有工具，但這一次一支都沒搜到：工具目錄寫找不到的那一段';

COMMENT ON COLUMN catalog.vw_catalog.sync_text IS '[total] 裝著的工具裡最後一次匯入的時刻 YYYY-MM-DD HH24:MI；沒有工具是破折號';

COMMENT ON COLUMN catalog.vw_catalog.tools_text IS '[total] 日誌匯出檔頭「工具」那一行：還裝著的每一支「名稱 版本」，照第一次匯入的先後，還沒啟用的接「（尚未啟用）」；沒有工具是破折號';

COMMENT ON COLUMN catalog.vw_catalog.ver IS '[change] 版本';

COMMENT ON COLUMN catalog.vw_catalog.date IS '[change] 日期';

COMMENT ON COLUMN catalog.vw_catalog.note IS '[change] 更新說明；[step] 這一步做什麼';

COMMENT ON COLUMN catalog.vw_catalog.image IS '[step] 截圖的完整路徑；沒有圖是空的';

COMMENT ON COLUMN catalog.vw_catalog.step_no IS '[step] 第幾步，從 1 起算';

COMMENT ON COLUMN catalog.vw_catalog.group_key IS '[group][palette] 哪一組：recent 最近使用、action 動作、tool 工具；組名寫在指令面板的 XAML';

COMMENT ON COLUMN catalog.vw_catalog.group_order IS '[group][palette] 打中的比例一樣時各組的先後：最近使用 0、動作 1、工具 2';

COMMENT ON COLUMN catalog.vw_catalog.group_total IS '[group][palette] 這一組本來有幾列，排各組誰在前時當分母';

COMMENT ON COLUMN catalog.vw_catalog.label IS '[palette] 第一行整行的字：工具名稱，或動作的名稱';

COMMENT ON COLUMN catalog.vw_catalog.pre IS '[palette] 第一行打中的字前面那一段；名稱沒打中是整行';

COMMENT ON COLUMN catalog.vw_catalog.hit IS '[palette] 第一行打中的那幾個字（照名稱原本的大小寫）；名稱沒打中是空字串';

COMMENT ON COLUMN catalog.vw_catalog.post IS '[palette] 第一行打中的字後面那一段；名稱沒打中是空字串';

COMMENT ON COLUMN catalog.vw_catalog.hint IS '[palette] 第二行的字：維護團隊或動作的說明；只有工具的說明打中時換成那一段說明，看得出為什麼列出它';

COMMENT ON COLUMN catalog.vw_catalog.action IS '[palette] 動作：catalog 回工具目錄、settings 開設定；工具那幾列是空的';

COMMENT ON COLUMN catalog.vw_catalog.event_type IS '[deed] 哪一種事：import 匯入、remove 移除、key 啟用、open 開啟';

COMMENT ON COLUMN catalog.vw_catalog.start_id IS '[deed] 在哪一次使用者動作裡做的：那個動作開始時 event_log 那一筆 start 的流水號；不在動作裡是空值';

COMMENT ON COLUMN catalog.vw_catalog.account IS '[deed] 誰做的：當時登入 Windows 的 網域\帳號';

COMMENT ON COLUMN catalog.vw_catalog.function_name IS '[deed] 由哪一支方法處理';

COMMENT ON COLUMN catalog.vw_catalog.message IS '[deed] 這件事寫成的一句：匯入 名稱 版本、移除 名稱、貼上工具金鑰，啟用 名稱（到期 日期）、開啟 名稱 版本';

COMMENT ON COLUMN catalog.vw_catalog.created_at IS '[named][deed] 發生的時刻';

COMMENT ON COLUMN catalog.vw_catalog.sort IS '同一種列的先後：[tool] 最近開過的在前；[rail][autostart] 第一次匯入的先後；[change] 新到舊；[step] 步驟順序；[group][palette] 組的先後 × 1000 ＋ 組裡的先後（最近使用是最近的在前，工具照匯入的先後），組的那一列在它的每一列前面；[named][deed] 流水號';
