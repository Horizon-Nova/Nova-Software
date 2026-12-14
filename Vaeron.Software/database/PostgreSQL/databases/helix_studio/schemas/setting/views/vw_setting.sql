-- 設定這個主題讀的每一樣東西：設定對話框的左邊（分類、節、工具）、右邊（每一節、每一項、使用紀錄）、看著的那一支工具、平台啟動時套用的值，與日誌要的每一次改設定、解鎖、鎖定；同一主題的不同東西用 type 區分
-- 每一項的名稱、說明、選項與按鈕的字跟著設定代碼走，寫在這裡，設定頁的搜尋才比得到；現在的值、改過沒有、搜到哪幾項、選中哪一節、工具設定還開著幾秒都在這裡算
-- 畫面上的狀態資料庫看不到：平台查之前在同一個交易裡用 set_config('setting.ask', JSON, true) 交進來，沒交就是沒打字、沒選、沒收起
--   {"word": "封存", "section": "tools:InSpecTool", "shut": ["work"], "found": 2, "client": "2.1.5"}
--   word 搜尋設定打的字；section 選中的那一節（看工具時是 tools:工具代碼）；shut 收起來的分類；found 看工具時它自己的設定畫面搜到幾項（沒有跟著篩是 null）；client HelixStudio 的版本
-- 「已封存」那一行照 vw_archive（封存資料夾與裡面有哪些檔由平台在同一個交易裡用 archive.ask 交進來）；工具只讀 catalog.vw_catalog，不讀 catalog 表
-- 先後一律照 sort：一個數字排完整頁，分類排在它的第一節前面，節排在它的每一項前面，使用紀錄排在「工具套件」那一節的最後
CREATE VIEW setting.vw_setting AS
WITH ask AS (
    SELECT lower(btrim(coalesce(a ->> 'word', ''))) AS word,
           coalesce(a ->> 'section', '') AS section,
           coalesce(a -> 'shut', '[]'::jsonb) AS shut,
           (a ->> 'found')::integer AS found,
           coalesce(a ->> 'client', '') AS client
      FROM (SELECT coalesce(nullif(current_setting('setting.ask', true), '')::jsonb, '{}'::jsonb) AS a) AS one),
viewed AS (
    -- 看的是哪一支工具：選中的那一節是 tools:工具代碼；不是工具那一節是空字串
    SELECT CASE WHEN q.section LIKE 'tools:%' THEN substr(q.section, 7) ELSE '' END AS tool_no
      FROM ask AS q),
defs AS (
    -- 每一項設定的樣子：開關、選項、路徑或只看的資訊，屬於哪一節；只看的那幾項值前面的字、帶的那一顆按鈕
    SELECT d.*
      FROM (VALUES
            ('launchOnBoot'::character varying(14), 'toggle'::character varying(7), 'device'::character varying(7), 'general'::character varying(7),
             '開機時自動啟動'::character varying(50), '交接班不必手動開啟'::character varying(50), NULL::character varying(200),
             NULL::character varying(50), NULL::character varying(50), 6000::bigint),
            ('source', 'path', 'device', 'update', '套件庫資料夾', NULL, '平台從這個資料夾讀可以匯入的工具套件。廠區離線部署，不會連到外網。', NULL, NULL, 10000),
            ('toolKeyMinutes', 'choice', 'device', 'update', '工具設定解鎖多久', NULL, '輸入工具金鑰後，工具設定開放修改的時間；時間到自動鎖定，金鑰不留在這台電腦。', NULL, NULL, 11000),
            ('archiveDir', 'path', 'device', 'records', '封存資料夾', NULL, '每個月過完，上個月的紀錄封存到這裡；日誌和每支工具的畫面照樣查得到。換資料夾時，已封存的檔一起搬過去。', NULL, NULL, 13500),
            ('archived', 'info', 'device', 'records', '已封存', NULL, '要騰出硬碟空間時，在資料夾裡刪掉不要的月份。', NULL, '開啟資料夾', 13800),
            ('notifySound', 'toggle', 'device', 'notify', '通知音效', '廠區噪音大時通常關閉', NULL, NULL, NULL, 15000),
            ('bigTargets', 'toggle', 'work', 'floor', '大按鈕模式', '按鈕與輸入框加高到 44px 以上', NULL, NULL, NULL, 21000),
            ('textScale', 'choice', 'work', 'floor', '文字大小', NULL, '站在機台旁看螢幕時可以放大。', NULL, NULL, 22000),
            ('screenAwake', 'toggle', 'work', 'floor', '使用中保持螢幕不休眠', '作業中不會自動鎖定', NULL, NULL, NULL, 23000),
            ('highContrast', 'toggle', 'work', 'floor', '高對比顯示', '日照強的區域建議開啟', NULL, NULL, NULL, 24000),
            ('version', 'info', 'support', 'about', '版本', NULL, NULL, 'HelixStudio', NULL, 32000)
           ) AS d(setting_key, kind, area, section, label, inline_text, note, info_label, button, sort)),
areas AS (
    SELECT a.*
      FROM (VALUES
            ('device'::character varying(7), '這台電腦'::character varying(50), 1000::bigint),
            ('work', '工作方式', 19000),
            ('support', '支援', 30000),
            ('tools', '工具', 40000)
           ) AS a(area, label, sort)),
sections AS (
    SELECT s.*, a.label AS area_label
      FROM (VALUES
            ('general'::character varying(7), 'device'::character varying(7), '一般'::character varying(50), '這台電腦的啟動與登入行為，變更在下次開機生效。'::character varying(200), 5000::bigint),
            ('update', 'device', '工具套件', NULL, 9000),
            ('records', 'device', '紀錄', NULL, 13000),
            ('notify', 'device', '通知', NULL, 14000),
            ('floor', 'work', '現場操作與顯示', '針對戴手套、站著操作、廠區光線強的環境調整。', 20000),
            ('about', 'support', '關於本軟體', NULL, 31000)
           ) AS s(section, area, label, note, sort)
      JOIN areas AS a ON a.area = s.area),
options AS (
    -- 選項類那幾項可以選的值與它寫在畫面上的字
    SELECT o.*
      FROM (VALUES
            ('textScale'::character varying(14), 100, '標準 100%'::character varying(50), 1::bigint),
            ('textScale', 115, '放大 115%', 2),
            ('textScale', 130, '放大 130%', 3),
            ('toolKeyMinutes', 5, '5 分鐘', 1),
            ('toolKeyMinutes', 15, '15 分鐘', 2),
            ('toolKeyMinutes', 30, '30 分鐘', 3),
            ('toolKeyMinutes', 60, '60 分鐘', 4)
           ) AS o(setting_key, number, label, sort)),
fallback AS (
    -- 每一項最新的那一個建議值
    SELECT DISTINCT ON (f.setting_key) f.setting_key, f.enabled, f.number, f.path
      FROM setting.setting AS f
     WHERE f.type = 'fallback'
     ORDER BY f.setting_key, f.created_at DESC, f.id DESC),
changed AS (
    -- 每一項最新的那一次改值
    SELECT DISTINCT ON (c.setting_key) c.setting_key, c.enabled, c.number, c.path, c.created_at
      FROM setting.setting AS c
     WHERE c.type = 'change'
     ORDER BY c.setting_key, c.created_at DESC, c.id DESC),
current AS (
    -- 每一項現在的值：最新那一次改的值，沒改過就是建議值
    SELECT d.*,
           s.label AS section_label,
           s.note AS section_note,
           s.area_label,
           CASE WHEN c.setting_key IS NULL THEN f.enabled ELSE c.enabled END AS enabled,
           CASE WHEN c.setting_key IS NULL THEN f.number ELSE c.number END AS number,
           CASE WHEN c.setting_key IS NULL THEN f.path ELSE c.path END AS path,
           f.enabled AS fallback_enabled, f.number AS fallback_number, f.path AS fallback_path,
           f.setting_key IS NOT NULL AS has_fallback,
           c.created_at AS changed_at
      FROM defs AS d
      JOIN sections AS s ON s.section = d.section
      LEFT JOIN fallback AS f ON f.setting_key = d.setting_key
      LEFT JOIN changed AS c ON c.setting_key = d.setting_key),
shown AS (
    -- 每一項寫在畫面上的值與它跟建議的一不一樣：開關寫開啟或關閉，選項寫那個選項的字，路徑寫路徑，已封存照 vw_archive；版本不在資料庫，搜尋不比它
    SELECT c.*,
           (CASE c.kind
                 WHEN 'toggle' THEN CASE WHEN c.enabled THEN '開啟' ELSE '關閉' END
                 WHEN 'choice' THEN (SELECT o.label FROM options AS o WHERE o.setting_key = c.setting_key AND o.number = c.number)
                 WHEN 'path' THEN c.path
                 ELSE CASE c.setting_key WHEN 'archived' THEN (SELECT v.archived_text FROM archive.vw_archive AS v WHERE v.type = 'total') END END)::character varying(32767) AS shown_text,
           c.kind <> 'info' AND c.has_fallback
             AND (c.enabled IS DISTINCT FROM c.fallback_enabled OR c.number IS DISTINCT FROM c.fallback_number OR c.path IS DISTINCT FROM c.fallback_path) AS moved
      FROM current AS c),
tools AS (
    -- 裝著的每一支工具（照第一次匯入的先後）：照工具目錄的 vw_catalog，不讀 catalog 表
    SELECT r.tool_no, r.name, r.entry, r.home, r.settings, r.code, r.expires_text, r.activated_text, r.opens, r.last_open_text, r.last_open_at, r.sort
      FROM catalog.vw_catalog AS r
     WHERE r.type = 'rail'),
minutes AS (
    SELECT coalesce((SELECT c.number FROM current AS c WHERE c.setting_key = 'toolKeyMinutes'), 5) AS minutes),
unlocked AS (
    -- 有設定畫面的每一支工具的設定還開著幾秒、到幾點鎖定：最新那一次是解鎖就從那一刻算幾分鐘；過了或之後提早鎖定，秒數是 0、沒有鎖定的時刻
    SELECT t.*,
           m.minutes,
           coalesce(CASE WHEN l.type = 'unlock'
                         THEN greatest(0, ceil(extract(epoch FROM l.created_at + make_interval(mins => l.minutes) - now())))
                    END, 0)::integer AS seconds,
           CASE WHEN l.type = 'unlock' AND l.created_at + make_interval(mins => l.minutes) > now()
                THEN l.created_at + make_interval(mins => l.minutes)
           END AS until_at
      FROM tools AS t
     CROSS JOIN minutes AS m
      LEFT JOIN LATERAL (
            SELECT one.type, one.minutes, one.created_at
              FROM setting.setting AS one
             WHERE one.type IN ('unlock', 'lock') AND one.tool_no = t.tool_no
             ORDER BY one.created_at DESC, one.id DESC
             LIMIT 1) AS l ON true
     WHERE coalesce(t.settings, '') <> ''),
ledger AS (
    -- 每支工具的使用紀錄：第一次啟用、開過幾次與最後一次（照工具目錄）、解鎖過幾次與最後一次、最新那一把金鑰的到期日
    SELECT t.*,
           (SELECT count(*) FROM setting.setting AS u WHERE u.type = 'unlock' AND u.tool_no = t.tool_no) AS unlocks,
           (SELECT max(u.created_at) FROM setting.setting AS u WHERE u.type = 'unlock' AND u.tool_no = t.tool_no) AS last_unlock,
           (CASE WHEN t.code IS NULL THEN '—' ELSE t.expires_text END)::character varying(10) AS ledger_expires
      FROM tools AS t),
ledger_words AS (
    -- 「工具套件」那一節的使用紀錄表也搜得到：說明、欄名、每一支工具的名稱與到期日
    SELECT '每支工具的使用紀錄，最近用過的在前 工具 啟用時間 開啟次數 最後開啟 解鎖次數 最後解鎖 金鑰到期 '
           || coalesce(string_agg(l.name || ' ' || l.ledger_expires, ' '), '') AS words
      FROM ledger AS l),
searched AS (
    -- 每一項搜尋比對的字（小寫）：名稱、說明、值前面的字、節名、節的說明、分類名、現在的值、每一個選項、看得到的按鈕上的字；工具套件那一節連使用紀錄表
    SELECT c.*,
           lower(concat_ws(' ', c.label, c.inline_text, c.note, c.info_label, c.section_label, c.section_note, c.area_label, c.shown_text,
                           (SELECT string_agg(o.label, ' ') FROM options AS o WHERE o.setting_key = c.setting_key),
                           CASE WHEN c.kind = 'path' THEN '選擇資料夾…' END,
                           c.button,
                           CASE WHEN c.moved THEN '回復建議值' END,
                           CASE WHEN c.section = 'update' THEN (SELECT w.words FROM ledger_words AS w) END)) AS search_text
      FROM shown AS c),
hits AS (
    -- 這一次搜到的每一項：搜尋比對的字裡有打的字（沒打字是每一項）
    SELECT s.*
      FROM searched AS s
     CROSS JOIN ask AS q
     WHERE strpos(s.search_text, q.word) > 0),
listed_tools AS (
    -- 左邊列的每一支有設定畫面的工具：名稱裡有打的字；名稱沒有、看著它時它自己的設定畫面搜到了也列
    SELECT u.*
      FROM unlocked AS u
     CROSS JOIN ask AS q
     CROSS JOIN viewed AS v
     WHERE strpos(lower(u.name), q.word) > 0
        OR (u.tool_no = v.tool_no AND coalesce(q.found, 0) > 0)),
listed_sections AS (
    -- 有搜到設定的每一節（使用紀錄跟著它那一節）
    SELECT s.*
      FROM sections AS s
     WHERE EXISTS (SELECT 1 FROM hits AS h WHERE h.section = s.section)),
listed_areas AS (
    -- 有搜到設定的每一個分類；「工具」那一個要有列出的工具
    SELECT a.*,
           NOT EXISTS (SELECT 1 FROM ask AS q, jsonb_array_elements_text(q.shut) AS one WHERE one = a.area) AS expanded
      FROM areas AS a
     WHERE (a.area <> 'tools' AND EXISTS (SELECT 1 FROM hits AS h WHERE h.area = a.area))
        OR (a.area = 'tools' AND EXISTS (SELECT 1 FROM listed_tools))),
chosen AS (
    -- 選中的那一節：看的是一支有設定畫面的工具就不動；在這一次搜到的節裡就是它；都不是就落到第一節
    SELECT CASE WHEN EXISTS (SELECT 1 FROM unlocked AS u CROSS JOIN viewed AS v WHERE u.tool_no = v.tool_no)
                  OR EXISTS (SELECT 1 FROM listed_sections AS s WHERE s.section = q.section)
                THEN q.section
                ELSE coalesce((SELECT s.section FROM listed_sections AS s ORDER BY s.sort LIMIT 1), '') END::character varying(262) AS section
      FROM ask AS q),
navs AS (
    -- 左邊的每一列：分類，與展開著的分類底下的每一節、每一支工具
    SELECT 'area'::character varying(7) AS kind, a.area, a.area::character varying(262) AS key, a.label, a.expanded, false AS chosen, false AS open, NULL::timestamp with time zone AS until_at, a.sort
      FROM listed_areas AS a
    UNION ALL
    SELECT 'section', s.area, s.section, s.label, false, s.section = c.section, false, NULL, s.sort
      FROM listed_sections AS s
     CROSS JOIN chosen AS c
      JOIN listed_areas AS a ON a.area = s.area AND a.expanded
    UNION ALL
    SELECT 'tool', 'tools', 'tools:' || t.tool_no, t.name, false, 'tools:' || t.tool_no = c.section, t.seconds > 0, t.until_at,
           40000 + row_number() OVER (ORDER BY t.sort)
      FROM listed_tools AS t
     CROSS JOIN chosen AS c
      JOIN listed_areas AS a ON a.area = 'tools' AND a.expanded),
deeds AS (
    -- 每一次改設定、解鎖、鎖定（日誌讀它）：哪一項改成什麼，名稱與選項的字照這一支；工具名稱取那一刻裝著的那一次匯入（照 vw_catalog）
    SELECT s.*,
           coalesce(n.name, s.tool_no)::character varying(255) AS tool_name,
           coalesce(d.label, s.setting_key) AS setting_label,
           (SELECT o.label FROM options AS o WHERE o.setting_key = s.setting_key AND o.number = s.number) AS option_label
      FROM setting.setting AS s
      LEFT JOIN defs AS d ON d.setting_key = s.setting_key
      LEFT JOIN LATERAL (
            SELECT one.name
              FROM catalog.vw_catalog AS one
             WHERE one.type = 'named' AND one.tool_no = s.tool_no AND one.created_at <= s.created_at
             ORDER BY one.created_at DESC, one.id DESC
             LIMIT 1) AS n ON true
     WHERE s.type IN ('change', 'unlock', 'lock'))
SELECT 'nav'::character varying(10) AS type,
       n.area::character varying(7) AS area,
       NULL::character varying(7) AS section,
       NULL::character varying(14) AS setting_key,
       n.kind::character varying(7) AS kind,
       n.label::character varying(50) AS label,
       NULL::character varying(50) AS section_label,
       NULL::character varying(50) AS area_label,
       NULL::character varying(50) AS inline_text,
       NULL::character varying(200) AS note,
       NULL::character varying(251) AS desc_text,
       NULL::character varying(50) AS info_label,
       NULL::character varying(50) AS button,
       NULL::boolean AS enabled,
       NULL::integer AS number,
       NULL::character varying(32767) AS path,
       NULL::boolean AS fallback_enabled,
       NULL::integer AS fallback_number,
       NULL::character varying(32767) AS fallback_path,
       NULL::character varying(32767) AS value_text,
       NULL::boolean AS moved,
       NULL::character varying(9) AS saved_text,
       NULL::text AS search_text,
       NULL::character varying(255) AS tool_no,
       NULL::character varying(255) AS entry,
       NULL::character varying(32767) AS home,
       NULL::character varying(1023) AS settings,
       NULL::integer AS minutes,
       NULL::integer AS unlock_seconds,
       to_char(n.until_at, 'HH24:MI')::character varying(5)::character varying(5) AS until_text,
       NULL::character varying(16) AS activated_text,
       NULL::integer AS opens,
       NULL::character varying(16) AS last_open_text,
       NULL::integer AS unlocks,
       NULL::character varying(16) AS last_unlock_text,
       NULL::character varying(10) AS expires_text,
       n.key::character varying(262) AS key,
       n.expanded::boolean AS expanded,
       n.chosen::boolean AS chosen,
       n.open::boolean AS open,
       NULL::integer AS count,
       NULL::boolean AS named,
       NULL::boolean AS reverted,
       NULL::text AS layout,
       NULL::integer AS id,
       NULL::character varying(8) AS event_type,
       NULL::integer AS start_id,
       NULL::character varying(256) AS account,
       NULL::character varying(2047) AS function_name,
       NULL::text AS message,
       NULL::timestamp with time zone AS created_at,
       n.sort::bigint AS sort
  FROM navs AS n
UNION ALL
SELECT 'section',
       s.area,
       s.section,
       NULL, NULL,
       s.label,
       s.label,
       s.area_label,
       NULL,
       s.note,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL,
       s.sort
  FROM listed_sections AS s
UNION ALL
SELECT 'setting',
       c.area,
       c.section,
       c.setting_key,
       c.kind,
       c.label,
       c.section_label,
       c.area_label,
       c.inline_text,
       c.note,
       nullif(concat_ws(' ', c.inline_text, c.note), '')::character varying(251),
       c.info_label,
       c.button,
       c.enabled,
       c.number,
       c.path,
       c.fallback_enabled,
       c.fallback_number,
       c.fallback_path,
       (CASE WHEN c.setting_key = 'version' THEN q.client ELSE c.shown_text END)::character varying(32767),
       c.moved,
       (CASE WHEN c.kind = 'info' OR c.changed_at IS NULL THEN '' ELSE '已儲存 ' || to_char(c.changed_at, 'HH24:MI') END)::character varying(9),
       c.search_text,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL,
       c.sort
  FROM hits AS c
 CROSS JOIN ask AS q
UNION ALL
SELECT 'option',
       NULL, NULL,
       o.setting_key,
       NULL,
       o.label,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       o.number,
       NULL, NULL, NULL, NULL,
       o.label,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       o.sort
  FROM options AS o
UNION ALL
SELECT 'tool',
       'tools',
       NULL, NULL, NULL,
       t.name,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL,
       t.tool_no,
       t.entry,
       t.home,
       t.settings,
       t.minutes,
       t.seconds,
       to_char(t.until_at, 'HH24:MI')::character varying(5),
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       t.seconds > 0,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       40000 + row_number() OVER (ORDER BY t.sort)
  FROM unlocked AS t
UNION ALL
SELECT 'pane',
       'tools',
       NULL, NULL, NULL,
       t.name,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL,
       t.tool_no,
       t.entry,
       t.home,
       t.settings,
       t.minutes,
       t.seconds,
       to_char(t.until_at, 'HH24:MI')::character varying(5),
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       t.seconds > 0,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       0
  FROM unlocked AS t
  JOIN viewed AS v ON v.tool_no = t.tool_no
UNION ALL
SELECT 'ledger',
       'device',
       'update',
       NULL, NULL,
       l.name,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL,
       l.tool_no,
       NULL, NULL, NULL, NULL, NULL, NULL,
       l.activated_text,
       l.opens,
       l.last_open_text,
       l.unlocks::integer,
       coalesce(to_char(l.last_unlock, 'YYYY-MM-DD HH24:MI'), '—')::character varying(16),
       l.ledger_expires,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL,
       12000 + row_number() OVER (ORDER BY l.last_open_at DESC NULLS LAST, l.name)
  FROM ledger AS l
 WHERE EXISTS (SELECT 1 FROM listed_sections AS s WHERE s.section = 'update')
UNION ALL
SELECT 'ledgerhead',
       'device',
       'update',
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       12000
 WHERE EXISTS (SELECT 1 FROM listed_sections AS s WHERE s.section = 'update')
UNION ALL
SELECT 'layout',
       NULL, NULL,
       y.setting_key,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL,
       y.layout,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       0
  FROM (SELECT DISTINCT ON (one.setting_key) one.setting_key, one.layout
          FROM setting.setting AS one
         WHERE one.type = 'layout'
         ORDER BY one.setting_key, one.created_at DESC, one.id DESC) AS y
UNION ALL
SELECT 'moved',
       NULL, NULL,
       c.setting_key,
       c.kind,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       c.fallback_enabled,
       c.fallback_number,
       c.fallback_path,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       c.sort
  FROM shown AS c
 WHERE c.moved
UNION ALL
SELECT 'blank',
       NULL, NULL,
       c.setting_key,
       c.kind,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       c.sort
  FROM current AS c
 WHERE c.kind = 'path' AND coalesce(c.fallback_path, '') = ''
UNION ALL
SELECT 'state',
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL,
       m.minutes,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       c.section,
       NULL, NULL, NULL,
       ((SELECT count(*) FROM hits) + coalesce(q.found, 0))::integer,
       EXISTS (SELECT 1 FROM unlocked AS u CROSS JOIN viewed AS v WHERE u.tool_no = v.tool_no AND strpos(lower(u.name), q.word) > 0),
       EXISTS (SELECT 1 FROM setting.setting AS r
                WHERE r.type = 'revert'
                  AND NOT EXISTS (SELECT 1 FROM setting.setting AS c WHERE c.type = 'change' AND c.created_at > r.created_at)),
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       0
  FROM minutes AS m
 CROSS JOIN chosen AS c
 CROSS JOIN ask AS q
UNION ALL
SELECT 'deed',
       NULL, NULL,
       d.setting_key,
       NULL,
       d.tool_name::character varying(50),
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL,
       d.tool_no,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       d.id,
       d.type,
       d.start_id,
       d.account,
       ('SettingsLogic.' || CASE d.type WHEN 'change' THEN 'Change' WHEN 'unlock' THEN 'Unlock' ELSE 'Lock' END)::character varying(2047),
       CASE d.type
            WHEN 'change' THEN d.setting_label || ' 改成 '
                               || coalesce(d.option_label, CASE d.enabled WHEN true THEN '開啟' WHEN false THEN '關閉' END, d.path, d.number::text, '—')
            WHEN 'unlock' THEN '用工具金鑰解鎖 ' || d.tool_name || ' 的設定 ' || d.minutes || ' 分鐘'
            ELSE '鎖定 ' || d.tool_name || ' 的設定' END,
       d.created_at,
       d.id
  FROM deeds AS d
 ORDER BY sort, type;

\if :invoker
-- 用查詢的人自己的權限讀表（列級安全照查詢的人算）；PostgreSQL 15 之前沒有這個選項
ALTER VIEW setting.vw_setting SET (security_invoker = true);
\endif

-- 程式帳號（helix_app）讀這一支
GRANT SELECT ON setting.vw_setting TO helix_app;

COMMENT ON VIEW setting.vw_setting IS '設定：nav 左邊的一列（分類、展開著的分類底下的節與工具）；section 搜到設定的一節；setting 搜到的一項設定（名稱、說明、現在的值、跟建議的不一樣、最後一次改的時刻、搜尋比對的字）；option 選項類可以選的一個值；tool 一支有設定畫面的工具（還開著幾秒、到幾點鎖定）；pane 看著的那一支工具；ledgerhead 使用紀錄那一塊的開頭（說明與欄名寫在設定頁的 XAML）；ledger 每支工具的使用紀錄一列；moved 跟建議值不一樣的一項（回復建議值照它寫回去，不管有沒有搜到）；blank 還沒有建議值的一個資料夾（平台啟動時補上這台電腦的位置）；layout 一張表格最新的版面；state 整份設定的狀態（全部都是建議值、解鎖幾分鐘、搜到幾項、選中哪一節）；deed 一次改設定、解鎖或鎖定（日誌）。整頁照 sort 一個數字排。打的字、選中的節、收起的分類由平台在同一個交易裡用 set_config(''setting.ask'', …, true) 交進來';

COMMENT ON COLUMN setting.vw_setting.type IS 'nav＝左邊的一列；section＝一節；setting＝一項設定；option＝一個選項；tool＝一支有設定畫面的工具；pane＝看著的那一支工具；ledgerhead＝使用紀錄的開頭；ledger＝一支工具的使用紀錄；moved＝跟建議值不一樣的一項；blank＝還沒有建議值的資料夾；layout＝一張表格的版面；state＝整份設定的狀態；deed＝一次改設定、解鎖或鎖定';

COMMENT ON COLUMN setting.vw_setting.area IS '[nav][section][setting][tool][pane][ledger] 屬於哪一個分類：device 這台電腦、work 工作方式、support 支援、tools 工具';

COMMENT ON COLUMN setting.vw_setting.section IS '[section][setting][ledgerhead][ledger] 屬於哪一節：general 一般、update 工具套件、records 紀錄、notify 通知、floor 現場操作與顯示、about 關於本軟體';

COMMENT ON COLUMN setting.vw_setting.setting_key IS '[setting][option][moved][blank][deed] 哪一項（見 setting.setting_key）；version 是只看的版本、archived 是只看的已封存；[layout] 哪一張表';

COMMENT ON COLUMN setting.vw_setting.kind IS '[setting][moved][blank] 長什麼樣：toggle 開關、choice 選項、path 資料夾、info 只看；[nav] 哪一種列：area 分類、section 一節、tool 一支工具';

COMMENT ON COLUMN setting.vw_setting.label IS '[nav][section] 名稱；[setting] 這一項的名稱；[option] 選項的字；[tool][pane][ledger] 工具名稱；[deed] 那一刻裝著的工具名稱（解鎖、鎖定）';

COMMENT ON COLUMN setting.vw_setting.section_label IS '[section][setting] 那一節的名稱';

COMMENT ON COLUMN setting.vw_setting.area_label IS '[section][setting] 那一節所在分類的名稱（節的標題前面那一段）';

COMMENT ON COLUMN setting.vw_setting.inline_text IS '[setting] 開關的一句說明；沒有是空的';

COMMENT ON COLUMN setting.vw_setting.note IS '[section] 節名下面那一句；[setting] 這一項的說明；沒有是空的';

COMMENT ON COLUMN setting.vw_setting.desc_text IS '[setting] 寫在名稱下面那一行的說明：開關的那一句與說明接在一起；沒有是空的';

COMMENT ON COLUMN setting.vw_setting.info_label IS '[setting] 只看的那幾項值前面的字（版本前面的 HelixStudio）；沒有是空的';

COMMENT ON COLUMN setting.vw_setting.button IS '[setting] 只看的那一項帶的文字按鈕（已封存：開啟資料夾）；沒有是空的';

COMMENT ON COLUMN setting.vw_setting.enabled IS '[setting] 開關類現在的值';

COMMENT ON COLUMN setting.vw_setting.number IS '[setting] 數字類現在的值；[option] 這個選項的值';

COMMENT ON COLUMN setting.vw_setting.path IS '[setting] 路徑類現在的值';

COMMENT ON COLUMN setting.vw_setting.fallback_enabled IS '[setting][moved] 開關類資訊部建議的值；「回復建議值」照它改回去';

COMMENT ON COLUMN setting.vw_setting.fallback_number IS '[setting][moved] 數字類資訊部建議的值';

COMMENT ON COLUMN setting.vw_setting.fallback_path IS '[setting][moved] 路徑類資訊部建議的值；這台電腦第一次開平台前是空的';

COMMENT ON COLUMN setting.vw_setting.value_text IS '[setting] 現在的值寫在畫面上的字：開關是開啟或關閉、選項是那個選項的字、路徑是路徑、已封存是「第一個月 ～ 最後一個月 · 幾個月 · 共多大」（照 vw_archive）、版本是交進來的 HelixStudio 版本；[option] 選項的字';

COMMENT ON COLUMN setting.vw_setting.moved IS '[setting] 現在的值跟資訊部建議的不一樣';

COMMENT ON COLUMN setting.vw_setting.saved_text IS '[setting] 改過的那一項寫「已儲存 HH24:MI」（最後一次改的時刻）；沒改過、只看的是空字串';

COMMENT ON COLUMN setting.vw_setting.search_text IS '[setting] 搜尋比對的字（小寫）：名稱、說明、值前面的字、節名與說明、分類名、現在的值、每一個選項、看得到的按鈕上的字；工具套件那一節連使用紀錄表的字';

COMMENT ON COLUMN setting.vw_setting.tool_no IS '[tool][pane][ledger][deed] 工具代碼';

COMMENT ON COLUMN setting.vw_setting.entry IS '[tool][pane] 要載入的組件檔名';

COMMENT ON COLUMN setting.vw_setting.home IS '[tool][pane] 工具的檔案在哪一個資料夾';

COMMENT ON COLUMN setting.vw_setting.settings IS '[tool][pane] 設定畫面的型別全名';

COMMENT ON COLUMN setting.vw_setting.minutes IS '[tool][pane][state] 輸入工具金鑰後解鎖幾分鐘（toolKeyMinutes 現在的值）';

COMMENT ON COLUMN setting.vw_setting.unlock_seconds IS '[tool][pane] 這支工具的設定還開著幾秒；鎖著是 0';

COMMENT ON COLUMN setting.vw_setting.until_text IS '[nav][tool][pane] 解鎖著時到幾點自動鎖定 HH24:MI，照資料庫的時區；鎖著是空的';

COMMENT ON COLUMN setting.vw_setting.activated_text IS '[ledger] 第一次啟用的時刻 YYYY-MM-DD HH24:MI；沒啟用過是破折號';

COMMENT ON COLUMN setting.vw_setting.opens IS '[ledger] 開過幾次';

COMMENT ON COLUMN setting.vw_setting.last_open_text IS '[ledger] 最後一次開啟 YYYY-MM-DD HH24:MI；沒開過是破折號';

COMMENT ON COLUMN setting.vw_setting.unlocks IS '[ledger] 解鎖過幾次';

COMMENT ON COLUMN setting.vw_setting.last_unlock_text IS '[ledger] 最後一次解鎖 YYYY-MM-DD HH24:MI；沒解鎖過是破折號';

COMMENT ON COLUMN setting.vw_setting.expires_text IS '[ledger] 最新那一把工具金鑰的到期日 YYYY-MM-DD，完全免費的也照寫 9999-01-01；沒啟用過是破折號';

COMMENT ON COLUMN setting.vw_setting.key IS '[nav] 分類的代碼、節的代碼，或 tools:工具代碼；[state] 選中的那一節：交進來的那一節還在（或看的是一支有設定畫面的工具）就是它，否則是這一次搜到的第一節，一節都沒有是空字串';

COMMENT ON COLUMN setting.vw_setting.expanded IS '[nav] 分類展開著（不在交進來收起的那幾個裡）';

COMMENT ON COLUMN setting.vw_setting.chosen IS '[nav] 選中的那一節或那一支工具';

COMMENT ON COLUMN setting.vw_setting.open IS '[nav] 那一支工具的設定解開著：換成打開的鎖頭與到幾點；[tool][pane] 設定還開著（鎖定鈕寫得進去）';

COMMENT ON COLUMN setting.vw_setting.count IS '[state] 「N 項設定」的 N：平台這一次搜到的幾項，看工具時加上交進來它自己的設定畫面搜到的幾項';

COMMENT ON COLUMN setting.vw_setting.named IS '[state] 看著的那一支工具名稱裡有打的字（沒打字也算）：整支都算搜到，它自己的設定畫面不再篩';

COMMENT ON COLUMN setting.vw_setting.reverted IS '[state] 按過「全部回復建議值」之後沒有再改任何一項：那一顆寫成已回復';

COMMENT ON COLUMN setting.vw_setting.layout IS '[layout] 那一張表（setting_key：log 日誌）使用者最後一次調過的版面 JSON，原樣交回共用表格';

COMMENT ON COLUMN setting.vw_setting.id IS '[deed] setting 那一列的流水號';

COMMENT ON COLUMN setting.vw_setting.event_type IS '[deed] 哪一種事：change 改設定、unlock 解鎖、lock 鎖定';

COMMENT ON COLUMN setting.vw_setting.start_id IS '[deed] 在哪一次使用者動作裡做的：那個動作開始時 event_log 那一筆 start 的流水號；不在動作裡是空值';

COMMENT ON COLUMN setting.vw_setting.account IS '[deed] 誰做的：當時登入 Windows 的 網域\帳號';

COMMENT ON COLUMN setting.vw_setting.function_name IS '[deed] 由哪一支方法處理';

COMMENT ON COLUMN setting.vw_setting.message IS '[deed] 這件事寫成的一句：「名稱 改成 值」、「用工具金鑰解鎖 工具 的設定 N 分鐘」、「鎖定 工具 的設定」';

COMMENT ON COLUMN setting.vw_setting.created_at IS '[deed] 發生的時刻';

COMMENT ON COLUMN setting.vw_setting.sort IS '整頁的先後：分類在它的第一節前面，節在它的每一項前面；[option] 同一項裡的先後；[ledger] 最近開過的在前，沒開過的照名稱；[deed] 流水號';
