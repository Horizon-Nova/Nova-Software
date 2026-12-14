-- 日誌這個主題讀的每一樣東西：日誌頁的每一筆，發生幾次就幾筆，不合併；type 區分總數那一列與每一筆
-- 三個主題接在一起：工具目錄（匯入、移除、啟用、開啟工具）讀 catalog.vw_catalog、設定（改設定、解鎖、鎖定）讀 setting.vw_setting，不讀它們的表；安裝、使用者的動作、錯誤是自己的 event_log
-- 一件事一筆：工具目錄、設定的事是在一次使用者動作裡做的（帶 start_id），就併進那個動作做完的那一筆（訊息接在後面、工具跟著它），不另列
-- event_log 過完的月份封存成檔：日期範圍涵蓋到時，平台在同一個交易裡把讀到的列交進來（archive.archived('event_log')），跟還在表裡的接在一起
-- 畫面上打的字、日期範圍、只看哪幾筆，資料庫看不到：平台查之前在同一個交易裡用 set_config('event_log.ask', JSON, true) 交進來，沒交就是每一筆
--   {"word": "匯入", "from": "2026-10-01", "to": null, "only": ["event_log:12", "catalog:3"]}
-- 事件名、訊息、輸入、花多久、時間的字、離現在多久、紅字、複製的那一段、篩過幾筆都在這裡寫好；新的在前（使用者按哪一欄排，平台照那一欄排；匯出的表照畫面的欄取這些字，CSV 怎麼寫在平台）
CREATE VIEW event_log.vw_event_log AS
WITH ask AS (
    SELECT lower(btrim(coalesce(a ->> 'word', ''))) AS word,
           nullif(a ->> 'from', '')::date AS lo,
           nullif(a ->> 'to', '')::date AS hi,
           CASE WHEN jsonb_typeof(a -> 'only') = 'array' THEN a -> 'only' END AS only
      FROM (SELECT coalesce(nullif(current_setting('event_log.ask', true), '')::jsonb, '{}'::jsonb) AS a) AS one),
logs AS (
    -- event_log 還在表裡的與這一次交進來的封存列（還在表裡的不接第二次）
    SELECT * FROM event_log.event_log
    UNION ALL
    SELECT *
      FROM jsonb_populate_recordset(NULL::event_log.event_log, archive.archived('event_log')) AS a
     WHERE NOT EXISTS (SELECT 1 FROM event_log.event_log AS t WHERE t.id = a.id)),
named_tools AS (
    -- 每一次匯入時的名稱：取那一刻裝著的名稱用（照 vw_catalog）
    SELECT n.tool_no, n.name, n.created_at, n.id
      FROM catalog.vw_catalog AS n
     WHERE n.type = 'named'),
deeds AS (
    -- 對著工具做的事（工具目錄的 deed）與改設定、解鎖、鎖定（設定的 deed），各主題寫好名稱與那一句；
    -- 在一次使用者動作裡做的帶著那個動作開始那一筆的流水號（start_id），併進那個動作，不另列一筆
    SELECT 'catalog'::character varying(9) AS source, c.id, c.event_type, c.created_at, c.start_id,
           c.name::character varying(255) AS tool_name, c.account, c.function_name, c.message
      FROM catalog.vw_catalog AS c
     WHERE c.type = 'deed'
    UNION ALL
    SELECT 'setting', s.id, s.event_type, s.created_at, s.start_id,
           CASE WHEN s.event_type = 'change' THEN NULL ELSE s.label END::character varying(255), s.account, s.function_name, s.message
      FROM setting.vw_setting AS s
     WHERE s.type = 'deed'),
merged AS (
    -- 一次使用者動作做出來的每一列，照開始那一筆的流水號併起來：對著哪幾支工具、做了哪幾件事（照發生的先後）
    SELECT d.start_id,
           string_agg(DISTINCT d.tool_name, '、' ORDER BY d.tool_name) AS tool_names,
           string_agg(d.message, '、' ORDER BY d.created_at, d.id) AS messages
      FROM deeds AS d
     WHERE d.start_id IS NOT NULL
     GROUP BY d.start_id),
acts AS (
    -- event_log 的每一列：工具名稱是這個動作做出來的列對著的工具，沒有就取那一刻裝著的那一次匯入；輸入一項一段；做完的那一筆找它開始的那一筆算花多久
    SELECT l.*,
           coalesce(g.tool_names, n.name, l.tool_no)::character varying(255) AS tool_name,
           g.messages AS deed_text,
           (SELECT string_agg((i.item ->> 'name') || ' ' || coalesce(nullif(i.item ->> 'value', ''), '—'), '；' ORDER BY i.at)
              FROM jsonb_array_elements(CASE WHEN jsonb_typeof(l.input) = 'array' THEN l.input ELSE '[]'::jsonb END) WITH ORDINALITY AS i(item, at)) AS input_text,
           (SELECT extract(epoch FROM l.created_at - s.created_at)::numeric FROM logs AS s WHERE s.id = l.start_id AND s.type = 'start' LIMIT 1) AS took
      FROM logs AS l
      LEFT JOIN LATERAL (
            SELECT one.name
              FROM named_tools AS one
             WHERE one.tool_no = l.tool_no AND one.created_at <= l.created_at
             ORDER BY one.created_at DESC, one.id DESC
             LIMIT 1) AS n ON true
      LEFT JOIN merged AS g ON g.start_id = CASE WHEN l.type = 'start' THEN l.id ELSE l.start_id END),
events AS (
    -- 不在使用者動作裡做的那幾件事，一件一筆
    SELECT d.source, d.id, d.event_type, d.created_at, d.tool_name, d.account, d.function_name, d.message,
           NULL::text AS input_text,
           NULL::text AS stack_trace
      FROM deeds AS d
     WHERE d.start_id IS NULL
    UNION ALL
    -- 不屬於任何一個主題的事：安裝、錯誤與畫面沒有回應是原文；使用者的動作寫成「動作 · 開始／成功／失敗 · 花多久」，做完那一筆接著這個動作做出來的事
    SELECT 'event_log', a.id, a.type, a.created_at, a.tool_name, a.account, a.function_name,
           CASE a.type
                WHEN 'start' THEN coalesce(a.action, '—') || ' · 開始'
                WHEN 'success' THEN coalesce(a.action, '—') || ' · 成功' || coalesce(' · ' || event_log.event_log_took(a.took), '') || coalesce(' · ' || a.deed_text, '')
                WHEN 'failure' THEN coalesce(a.action, '—') || ' · 失敗' || coalesce(' · ' || event_log.event_log_took(a.took), '') || coalesce(' · ' || nullif(a.message, ''), '') || coalesce(' · ' || a.deed_text, '')
                ELSE a.message END,
           a.input_text,
           a.stack_trace
      FROM acts AS a),
named AS (
    SELECT e.*,
           (CASE e.event_type
                 WHEN 'import' THEN '匯入工具'
                 WHEN 'remove' THEN '移除工具'
                 WHEN 'key' THEN '啟用工具'
                 WHEN 'open' THEN '開啟工具'
                 WHEN 'change' THEN '改設定'
                 WHEN 'unlock' THEN '解鎖設定'
                 WHEN 'lock' THEN '鎖定設定'
                 WHEN 'setup' THEN '安裝'
                 WHEN 'setup_fail' THEN '安裝失敗'
                 WHEN 'start' THEN '動作'
                 WHEN 'success' THEN '動作'
                 WHEN 'failure' THEN '動作'
                 WHEN 'error' THEN '錯誤'
                 WHEN 'hang' THEN '沒有回應'
                 ELSE e.event_type END)::character varying(10) AS event_name,
           to_char(e.created_at, 'YYYY-MM-DD HH24:MI:SS')::character varying(19) AS created_text,
           greatest(1, round(extract(epoch FROM now() - e.created_at)))::bigint AS ago
      FROM events AS e),
shown AS (
    -- 沒有值寫「—」；row_key 是哪一張表的哪一列；一打開先看的那一筆照每一筆算（最新的錯誤，沒有就是最新的那一筆）
    SELECT n.*,
           (n.source || ':' || n.id)::character varying(20) AS row_key,
           row_number() OVER (ORDER BY (n.event_type = 'error') DESC, n.created_at DESC, n.source, n.id DESC) = 1 AS first_pick,
           coalesce(n.tool_name, '—') AS tool_text,
           coalesce(n.account, '—') AS account_text,
           coalesce(n.function_name, '—') AS function_text,
           coalesce(nullif(n.input_text, ''), '—') AS input_shown,
           coalesce(nullif(n.message, ''), '—') AS message_text,
           coalesce(nullif(n.stack_trace, ''), '—') AS stack_text
      FROM named AS n),
found AS (
    -- 篩過的每一筆：訊息、事件、工具、方法、帳號、輸入或呼叫堆疊裡有打的字（不分大小寫），發生在日期範圍的那幾天裡（含結束那一天），交了「只看哪幾筆」就只留那幾筆
    SELECT s.*
      FROM shown AS s
     CROSS JOIN ask AS q
     WHERE (q.word = ''
            OR strpos(lower(s.message_text), q.word) > 0
            OR strpos(lower(s.event_name), q.word) > 0
            OR strpos(lower(s.tool_text), q.word) > 0
            OR strpos(lower(s.function_text), q.word) > 0
            OR strpos(lower(s.account_text), q.word) > 0
            OR strpos(lower(s.input_shown), q.word) > 0
            OR strpos(lower(s.stack_text), q.word) > 0)
       AND (q.lo IS NULL OR s.created_at::date >= q.lo)
       AND (q.hi IS NULL OR s.created_at::date <= q.hi)
       AND (q.only IS NULL OR s.row_key IN (SELECT one FROM jsonb_array_elements_text(q.only) AS one)))
SELECT 'total'::character varying(5) AS type,
       NULL::character varying(20) AS row_key,
       NULL::character varying(10) AS event_type,
       NULL::character varying(10) AS event_name,
       NULL::character varying(255) AS tool_name,
       NULL::character varying(256) AS account,
       NULL::character varying(2047) AS function_name,
       NULL::text AS input_text,
       NULL::text AS message,
       NULL::text AS stack_trace,
       NULL::timestamp with time zone AS created_at,
       NULL::date AS created_day,
       NULL::character varying(19) AS created_text,
       NULL::character varying(20) AS ago_text,
       NULL::boolean AS failed,
       NULL::character varying(6) AS ink,
       NULL::boolean AS first_pick,
       NULL::text AS copy_text,
       (SELECT count(*) FROM shown)::integer AS event_count,
       (SELECT count(*) FROM found)::integer AS shown_count,
       CASE WHEN EXISTS (SELECT 1 FROM shown) THEN '沒有符合的紀錄' ELSE '還沒有發生過任何事' END::character varying(20) AS none_text,
       coalesce((SELECT c.tools_text FROM catalog.vw_catalog AS c WHERE c.type = 'total'), '—')::text AS tools_text,
       0::bigint AS sort
UNION ALL
SELECT 'event',
       n.row_key,
       n.event_type,
       n.event_name,
       n.tool_text::character varying(255),
       n.account_text::character varying(256),
       n.function_text::character varying(2047),
       n.input_shown,
       n.message_text,
       n.stack_text,
       n.created_at,
       n.created_at::date,
       n.created_text,
       (CASE WHEN n.ago < 60 THEN n.ago || ' 秒前'
             WHEN n.ago < 3600 THEN n.ago / 60 || ' 分鐘前'
             WHEN n.ago < 86400 THEN n.ago / 3600 || ' 小時前'
             ELSE n.ago / 86400 || ' 天前' END)::character varying(20),
       n.event_type IN ('error', 'setup_fail', 'hang'),
       (CASE WHEN n.event_type IN ('error', 'setup_fail', 'hang') THEN 'Danger' ELSE '' END)::character varying(6),
       n.first_pick,
       -- 複製：一行一欄「欄名：值」；多行的值從下一行開始
       concat_ws(chr(10),
                 '時間：' || n.created_text,
                 '事件：' || n.event_name,
                 '工具：' || n.tool_text,
                 '帳號：' || n.account_text,
                 '方法：' || n.function_text,
                 '輸入：' || CASE WHEN strpos(n.input_shown, chr(10)) > 0 THEN chr(10) ELSE '' END || n.input_shown,
                 '訊息：' || CASE WHEN strpos(n.message_text, chr(10)) > 0 THEN chr(10) ELSE '' END || n.message_text,
                 '呼叫堆疊：' || CASE WHEN strpos(n.stack_text, chr(10)) > 0 THEN chr(10) ELSE '' END || n.stack_text),
       NULL, NULL, NULL, NULL,
       row_number() OVER (ORDER BY n.created_at DESC, n.source, n.id DESC)
  FROM found AS n
 ORDER BY type DESC, sort;

\if :invoker
-- 用查詢的人自己的權限讀表（列級安全照查詢的人算）；PostgreSQL 15 之前沒有這個選項
ALTER VIEW event_log.vw_event_log SET (security_invoker = true);
\endif

-- 程式帳號（helix_app）讀這一支
GRANT SELECT ON event_log.vw_event_log TO helix_app;

COMMENT ON VIEW event_log.vw_event_log IS '日誌：total 一列是全部幾筆、篩過幾筆、沒有列時寫什麼、匯出檔頭的工具；event 篩過的一件事一列，發生幾次就幾列，新的在前。對著工具做的事來自 catalog.vw_catalog，改設定與解鎖來自 setting.vw_setting，安裝、使用者的動作與錯誤來自 event_log（封存過的月份由平台在查詢時交進來）。打的字、日期範圍、只看哪幾筆由平台在同一個交易裡用 set_config(''event_log.ask'', …, true) 交進來';

COMMENT ON COLUMN event_log.vw_event_log.type IS 'total＝全部幾筆；event＝一件事';

COMMENT ON COLUMN event_log.vw_event_log.row_key IS '[event] 哪一張表的哪一列：catalog:流水號、setting:流水號、event_log:流水號；選一筆就認這個';

COMMENT ON COLUMN event_log.vw_event_log.event_type IS '[event] import 匯入工具、remove 移除工具、key 啟用工具、open 開啟工具、change 改設定、unlock 解鎖設定、lock 鎖定設定、setup 安裝、setup_fail 安裝失敗、start／success／failure 使用者的動作開始／成功／失敗、error 錯誤、hang 畫面沒有回應';

COMMENT ON COLUMN event_log.vw_event_log.event_name IS '[event] 事件寫在畫面上的字；使用者的動作開始與做完都是「動作」；搜尋也比對它';

COMMENT ON COLUMN event_log.vw_event_log.tool_name IS '[event] 哪一支工具，取那一刻裝著的名稱：工具的動作是那一支；平台的動作是它做出來的列對著的那幾支（以頓號隔開），沒有就是動作記的那一支；不是對著工具發生的是破折號';

COMMENT ON COLUMN event_log.vw_event_log.account IS '[event] 誰；沒有記到是破折號';

COMMENT ON COLUMN event_log.vw_event_log.function_name IS '[event] 由哪一支方法處理；沒有是破折號';

COMMENT ON COLUMN event_log.vw_event_log.input_text IS '[event] 這一次用了什麼值：「名稱 值；名稱 值」，照給的順序；不是使用者的動作、沒有輸入是破折號';

COMMENT ON COLUMN event_log.vw_event_log.message IS '[event] 訊息：工具與設定的事照那一列的值寫好；使用者的動作是「動作 · 開始」「動作 · 成功 · 花多久」「動作 · 失敗 · 花多久 · 原因」，這個動作做出來的工具與設定的事接在做完那一筆的最後（以頓號隔開），不另列一筆；原因有好幾行照原樣（例：送出時每一台沒成功的一行）；安裝、錯誤與畫面沒有回應是原文；沒有是破折號';

COMMENT ON COLUMN event_log.vw_event_log.stack_trace IS '[event] 錯誤時的呼叫堆疊；沒有是破折號';

COMMENT ON COLUMN event_log.vw_event_log.created_at IS '[event] 發生的時刻';

COMMENT ON COLUMN event_log.vw_event_log.created_day IS '[event] 發生在哪一天（台北）';

COMMENT ON COLUMN event_log.vw_event_log.created_text IS '[event] 發生的時刻 YYYY-MM-DD HH24:MI:SS';

COMMENT ON COLUMN event_log.vw_event_log.ago_text IS '[event] 查詢這一刻離發生多久，只寫最大的那一個單位：幾秒前、幾分鐘前、幾小時前、幾天前';

COMMENT ON COLUMN event_log.vw_event_log.failed IS '[event] 錯誤、安裝失敗或畫面沒有回應';

COMMENT ON COLUMN event_log.vw_event_log.ink IS '[event] 事件那一格的顏色：錯誤、安裝失敗、畫面沒有回應是 Danger（紅字），其他是空字串（照平常的字色）';

COMMENT ON COLUMN event_log.vw_event_log.first_pick IS '[event] 一打開日誌右邊先看的那一筆：每一筆裡最新的那一筆錯誤，沒有錯誤就是最新的那一筆；它被篩掉時沒有一筆是 true';

COMMENT ON COLUMN event_log.vw_event_log.copy_text IS '[event] 按複製時放進剪貼簿的字：時間、事件、工具、帳號、方法、輸入、訊息、呼叫堆疊，一行一欄「欄名：值」，沒有值寫破折號，多行的值從下一行開始';

COMMENT ON COLUMN event_log.vw_event_log.event_count IS '[total] 全部幾筆（含這一次交進來的封存列），不看打的字與日期';

COMMENT ON COLUMN event_log.vw_event_log.shown_count IS '[total] 篩過幾筆：表格工具列的「N 筆」、匯出檔頭的筆數';

COMMENT ON COLUMN event_log.vw_event_log.none_text IS '[total] 表格沒有列時寫的字：一筆都沒發生過是「還沒有發生過任何事」，有但篩不到是「沒有符合的紀錄」';

COMMENT ON COLUMN event_log.vw_event_log.tools_text IS '[total] 匯出檔頭「工具」那一行：還裝著的每一支「名稱 版本」，照第一次匯入的先後，還沒啟用的接「（尚未啟用）」（照 vw_catalog）；沒有工具是破折號';

COMMENT ON COLUMN event_log.vw_event_log.sort IS '[event] 新的在前；同一刻照來源與寫入的先後';
