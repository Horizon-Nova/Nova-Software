-- 軟體監控讀的每一樣東西：從發生過的事算出現在的樣子，再對上這一刻量到的每一個軟體；同一主題的不同東西用 type 區分
-- 量到的軟體與專注對話框上選的資料庫看不到：軟體監控查之前在同一個交易裡用 set_config('monitor.ask', JSON, true) 交進來，沒交就是沒有軟體、沒開對話框
--   {"programs": [{"key": "c:\\app\\a.exe", "ident": "C:\\App\\a.exe", "name": "A", "path": "C:\\App\\a.exe", "hung": false, "stopped": false, "exit_code": null, "priorities": [32], "session": 1, "critical": false}],
--    "self": "c:\\program files\\helixstudio\\helixstudio.exe", "windows": "C:\\Windows\\", "single": false, "capper": true, "admin": true,
--    "draft": {"key": "c:\\app\\a.exe", "up": "高", "down": "在標準以下", "free": ["c:\\app\\b.exe"]}}
--   programs 這一刻的每一個軟體（停止了的也在，stopped 是 true）：key 軟體監控認它的字（路徑小寫，沒有路徑的是名稱小寫）、ident 寫進 monitor.exe_path 的字、name 畫面上的名稱、path 完整路徑（讀不到是空字串）、
--     hung Windows 說它沒有回應、exit_code 停止時的結束代碼、priorities 每一個程序現在的優先順序類別值、session 登入工作階段（0 是系統的服務）、critical 系統關鍵程序；
--   self HelixStudio 自己的 key；windows Windows 資料夾（裡面的程式不讓出）；single 這台只有 1 顆核心；capper 開得了 CPU 使用率上限；admin 有系統管理員權限；
--   draft 開著的專注對話框：key 要專注的那一個、up 它的優先順序、down 其他軟體的優先順序、free 排除項目（key）
-- 優先順序的六階（工作管理員「設定優先順序」的字與 Windows 的值）只寫在這裡
CREATE VIEW monitor.vw_monitor AS
WITH ask AS (
    SELECT coalesce(a -> 'programs', '[]'::jsonb) AS programs,
           jsonb_typeof(a -> 'programs') = 'array' AS measured,
           coalesce(a ->> 'self', '') AS self,
           lower(coalesce(a ->> 'windows', '')) AS windows,
           coalesce((a ->> 'single')::boolean, false) AS single,
           coalesce((a ->> 'capper')::boolean, false) AS capper,
           coalesce((a ->> 'admin')::boolean, false) AS admin,
           coalesce(jsonb_typeof(a -> 'draft') = 'object', false) AS drafting,
           coalesce(a #>> '{draft,key}', '') AS draft_key,
           coalesce(a #>> '{draft,up}', '') AS draft_up,
           coalesce(a #>> '{draft,down}', '') AS draft_down,
           coalesce(a #> '{draft,free}', '[]'::jsonb) AS draft_free
      FROM (SELECT coalesce(nullif(current_setting('monitor.ask', true), '')::jsonb, '{}'::jsonb) AS a) AS one),
level AS (
    -- 工作管理員「設定優先順序」的六階，高到低
    SELECT l.*
      FROM (VALUES
            ('即時'::character varying(5), 256, 1::bigint),
            ('高', 128, 2),
            ('在標準以上', 32768, 3),
            ('標準', 32, 4),
            ('在標準以下', 16384, 5),
            ('低', 64, 6)
           ) AS l(level, priority, sort)),
program AS (
    -- 交進來的每一個軟體，先後照交進來的
    SELECT e.v ->> 'key' AS key,
           e.v ->> 'ident' AS ident,
           e.v ->> 'name' AS name,
           coalesce(e.v ->> 'path', '') AS path,
           coalesce((e.v ->> 'hung')::boolean, false) AS hung,
           coalesce((e.v ->> 'stopped')::boolean, false) AS stopped,
           (e.v ->> 'exit_code')::integer AS exit_code,
           ARRAY(SELECT jsonb_array_elements_text(coalesce(e.v -> 'priorities', '[]'::jsonb))::integer) AS priorities,
           coalesce((e.v ->> 'session')::integer, 0) AS session,
           coalesce((e.v ->> 'critical')::boolean, false) AS critical,
           e.at
      FROM ask AS q,
           jsonb_array_elements(q.programs) WITH ORDINALITY AS e(v, at)),
active AS (
    -- 現在專注的每一次：還沒有結束的 focus
    SELECT f.*
      FROM monitor.monitor AS f
     WHERE f.type = 'focus'
       AND NOT EXISTS (SELECT 1 FROM monitor.monitor AS u WHERE u.type = 'unfocus' AND u.focus_id = f.id)),
latest AS (
    -- 每一個軟體最近那一次專注
    SELECT DISTINCT ON (lower(f.exe_path)) f.*
      FROM monitor.monitor AS f
     WHERE f.type = 'focus'
     ORDER BY lower(f.exe_path), f.id DESC),
excluded AS (
    -- 現在專注的那幾次的排除項目
    SELECT e.*
      FROM monitor.monitor AS e
     WHERE e.type = 'exclude'
       AND EXISTS (SELECT 1 FROM active AS f WHERE f.id = e.focus_id)),
adjusted AS (
    -- 還沒改回去的每一筆改動；undo 是要改回去：專注的那一個自己的，是它那一次專注結束了；讓給專注的，是專注全部都沒了、它自己變成專注的、或專注把它排除了
    SELECT a.*,
           CASE WHEN lower(a.exe_path) = lower(af.exe_path)
                THEN EXISTS (SELECT 1 FROM monitor.monitor AS u WHERE u.type = 'unfocus' AND u.focus_id = a.focus_id)
                ELSE NOT EXISTS (SELECT 1 FROM active AS f)
                  OR EXISTS (SELECT 1 FROM active AS f WHERE lower(f.exe_path) = lower(a.exe_path))
                  OR EXISTS (SELECT 1 FROM excluded AS e WHERE lower(e.exe_path) = lower(a.exe_path))
           END AS undo
      FROM monitor.monitor AS a
      JOIN monitor.monitor AS af ON af.id = a.focus_id
     WHERE a.type = 'adjust'
       AND NOT EXISTS (SELECT 1 FROM monitor.monitor AS r WHERE r.type = 'restore' AND r.adjust_id = a.id)),
opened AS (
    -- 現在沒有回應的：hang 之後還沒有同一個軟體的 recover、stop
    SELECT h.*
      FROM monitor.monitor AS h
     WHERE h.type = 'hang'
       AND NOT EXISTS (SELECT 1 FROM monitor.monitor AS e WHERE e.type IN ('recover', 'stop') AND lower(e.exe_path) = lower(h.exe_path) AND e.id > h.id)),
target AS (
    -- 專注中、還在跑的每一個軟體與它的那一次專注（同一個軟體專注了好幾次取先專注的）
    SELECT DISTINCT ON (p.key) p.key, f.id AS focus_id, f.focus_priority
      FROM active AS f
      JOIN program AS p ON NOT p.stopped AND lower(p.ident) = lower(f.exe_path)
     ORDER BY p.key, f.id),
giving AS (
    -- 其他軟體照每一個專注勾的合起來讓出：優先順序取最低的那一階、CPU 使用率上限取最小的；網路有一個是封鎖就封鎖，否則取最小的上傳頻寬上限
    SELECT (SELECT l.priority FROM active AS f JOIN level AS l ON l.priority = coalesce(f.give_priority, 16384) WHERE f.give_cpu ORDER BY l.sort DESC LIMIT 1) AS give_priority,
           coalesce((SELECT min(f.cpu_cap) FROM active AS f WHERE f.give_cpu AND f.cpu_cap > 0), 0) AS cpu_cap,
           coalesce((SELECT bool_or(f.give_mem) FROM active AS f), false) AS give_mem,
           coalesce((SELECT bool_or(f.net_limit IS NULL) FROM active AS f WHERE f.give_net), false) AS blocked,
           (SELECT CASE WHEN bool_or(f.net_limit IS NULL) THEN NULL ELSE min(f.net_limit) END FROM active AS f WHERE f.give_net) AS net_limit,
           (SELECT count(*) FROM target)::integer AS target_count,
           (SELECT min(f.id) FROM active AS f) AS first_id),
named AS (
    -- 專注的每一次的名字：量到的軟體的名稱，量不到的是檔名去掉副檔名
    SELECT f.id,
           coalesce((SELECT p.name FROM program AS p WHERE lower(p.ident) = lower(f.exe_path) LIMIT 1),
                    regexp_replace(regexp_replace(lower(f.exe_path), '^.*[\\/]', ''), '\.[^.]*$', '')) AS name
      FROM active AS f),
freed AS (
    -- 對話框上的排除項目的名字，照勾的先後
    SELECT k.at,
           coalesce((SELECT p.name FROM program AS p WHERE p.key = k.key LIMIT 1),
                    regexp_replace(regexp_replace(k.key, '^.*[\\/]', ''), '\.[^.]*$', '')) AS name
      FROM ask AS q,
           jsonb_array_elements_text(q.draft_free) WITH ORDINALITY AS k(key, at)),
summary AS (
    -- 好幾支的名字：兩支以內寫名字，再多寫第一支加總數；其他軟體讓出的（最後一樣用「與」接）
    SELECT CASE WHEN (SELECT count(*) FROM named) <= 2 THEN coalesce((SELECT string_agg(n.name, '、' ORDER BY n.id) FROM named AS n), '')
                ELSE (SELECT n.name FROM named AS n ORDER BY n.id LIMIT 1) || ' 等 ' || (SELECT count(*) FROM named) || ' 支' END AS focus_name,
           CASE WHEN (SELECT count(*) FROM freed) = 0 THEN '沒有'
                WHEN (SELECT count(*) FROM freed) <= 2 THEN (SELECT string_agg(n.name, '、' ORDER BY n.at) FROM freed AS n)
                ELSE (SELECT n.name FROM freed AS n ORDER BY n.at LIMIT 1) || ' 等 ' || (SELECT count(*) FROM freed) || ' 支' END AS free_text,
           (SELECT array_remove(ARRAY[CASE WHEN bool_or(f.give_cpu) THEN 'CPU、磁碟' END,
                                      CASE WHEN bool_or(f.give_mem) THEN '記憶體' END,
                                      CASE WHEN bool_or(f.give_net) THEN '網路' END], NULL)
              FROM active AS f) AS words),
role_base AS (
    -- 每一個要調的軟體：專注的每一個照它選的優先順序、保留 1 顆核心；其他在使用者工作階段裡、不是系統關鍵、不是 Windows 自己、不是 HelixStudio 自己、不是排除項目的照勾的讓出
    SELECT p.key, p.ident, p.at,
           t.focus_id IS NOT NULL AS main,
           coalesce(t.focus_id, g.first_id) AS focus_id,
           CASE WHEN t.focus_id IS NULL THEN g.give_priority
                WHEN coalesce(t.focus_priority, 128) = 256 AND q.single THEN 128
                ELSE coalesce(t.focus_priority, 128) END AS priority_to,
           t.focus_id IS NOT NULL AND NOT q.single AS spare,
           t.focus_id IS NULL AND g.cpu_cap > 0 AND q.capper AS cap_on,
           t.focus_id IS NULL AND g.give_mem AS trim,
           t.focus_id IS NULL AND g.blocked AS block_on,
           CASE WHEN t.focus_id IS NULL THEN g.net_limit END AS net_limit,
           h.id IS NOT NULL AS held,
           coalesce(h.blocked, false) AS held_blocked,
           coalesce(h.throttled, false) AS held_throttled,
           coalesce(h.capped, false) AS held_capped,
           (SELECT u.priority_from FROM adjusted AS u WHERE u.undo AND u.priority_from IS NOT NULL AND lower(u.exe_path) = lower(p.ident) ORDER BY u.id LIMIT 1) AS priority_from
      FROM program AS p
     CROSS JOIN ask AS q
     CROSS JOIN giving AS g
      LEFT JOIN target AS t ON t.key = p.key
      LEFT JOIN LATERAL (
            -- 它已經調過、還沒改回去的（專注的那一個只看它這一次專注的）
            SELECT min(a.id) AS id, bool_or(a.blocked) AS blocked, bool_or(a.throttled) AS throttled, bool_or(a.capped) AS capped
              FROM adjusted AS a
             WHERE NOT a.undo
               AND lower(a.exe_path) = lower(p.ident)
               AND (t.focus_id IS NULL OR a.focus_id = t.focus_id)) AS h ON true
     WHERE NOT p.stopped
       AND p.key <> q.self
       AND (t.focus_id IS NOT NULL
            OR (g.target_count > 0
                AND NOT EXISTS (SELECT 1 FROM excluded AS e WHERE lower(e.exe_path) = lower(p.ident))
                AND p.session <> 0
                AND NOT p.critical
                AND p.path <> ''
                AND left(lower(p.path), length(q.windows)) <> q.windows))),
role AS (
    SELECT r.*,
           (CASE WHEN r.main THEN 'focus' ELSE 'give' END || ':' || coalesce(r.priority_to::text, '') || ':' || r.spare || ':' || r.cap_on || ':' || r.trim)::character varying(60) AS role
      FROM role_base AS r),
state AS (
    -- 每一個軟體的狀態：停止了照結束代碼；專注中；讓給專注的（還是調過的那個優先順序、不是排除的）；執行中
    SELECT p.key, p.stopped, p.at,
           s.focused,
           s.give_text,
           CASE WHEN p.stopped THEN CASE WHEN p.exit_code IS NULL THEN '已停止' WHEN p.exit_code = 0 THEN '已停止 · 成功' ELSE '已停止 · 失敗（結束代碼 ' || p.exit_code || '）' END
                WHEN s.focused THEN '專注中'
                WHEN NOT EXISTS (SELECT 1 FROM excluded AS e WHERE lower(e.exe_path) = lower(p.ident))
                 AND EXISTS (SELECT 1 FROM adjusted AS a WHERE NOT a.undo AND lower(a.exe_path) = lower(p.ident) AND (a.priority_to IS NULL OR a.priority_to = ANY (p.priorities)))
                     THEN '讓給 ' || (SELECT m.focus_name FROM summary AS m)
                ELSE '執行中' END AS state,
           CASE WHEN p.stopped THEN CASE WHEN p.exit_code IS NULL THEN '' WHEN p.exit_code = 0 THEN 'Success' ELSE 'Danger' END
                WHEN s.focused THEN 'Accent'
                ELSE '' END AS state_ink
      FROM program AS p
     CROSS JOIN LATERAL (
            SELECT count(*) > 0 AS focused,
                   coalesce(nullif(array_to_string(array_remove(ARRAY[CASE WHEN bool_or(f.give_cpu) THEN 'CPU、磁碟' END,
                                                                      CASE WHEN bool_or(f.give_mem) THEN '記憶體' END,
                                                                      CASE WHEN bool_or(f.give_net) THEN '網路' END], NULL), '、'), ''), '只調高優先順序') AS give_text
              FROM active AS f
             WHERE lower(f.exe_path) = lower(p.ident)) AS s),
shown AS (
    -- 沒有回應、還在跑的每一個軟體
    SELECT h.id, h.exe_path, h.created_at, p.key, p.ident
      FROM opened AS h
      JOIN program AS p ON NOT p.stopped AND lower(p.ident) = lower(h.exe_path))
SELECT 'focus'::character varying(12) AS type,
       f.id,
       lower(f.exe_path)::character varying(32767) AS row_key,
       f.exe_path,
       NULL::integer AS focus_id,
       f.give_cpu,
       f.give_mem,
       f.give_net,
       f.focus_priority,
       f.give_priority,
       NULL::character varying(5) AS focus_level,
       NULL::character varying(5) AS give_level,
       f.cpu_cap,
       f.net_limit,
       NULL::character varying(3) AS cap_text,
       NULL::character varying(7) AS limit_text,
       NULL::character varying(5) AS net_mode,
       NULL::integer AS priority_from,
       NULL::integer AS priority_to,
       NULL::bigint AS affinity_from,
       NULL::bigint AS affinity_to,
       NULL::boolean AS capped,
       NULL::boolean AS blocked,
       NULL::boolean AS throttled,
       NULL::boolean AS set_now,
       NULL::boolean AS main,
       NULL::boolean AS spare,
       NULL::boolean AS cap_on,
       NULL::boolean AS trim,
       NULL::boolean AS held,
       NULL::character varying(60) AS role,
       NULL::character varying(7) AS write_type,
       NULL::character varying(8) AS since_text,
       NULL::integer AS hang_count,
       NULL::character varying(20) AS tail,
       NULL::boolean AS focused,
       NULL::text AS state,
       NULL::character varying(7) AS state_ink,
       NULL::boolean AS state_bold,
       NULL::character varying(4) AS focus_text,
       NULL::text AS focus_value,
       NULL::text AS state_extra,
       NULL::character varying(9) AS detail_ink,
       NULL::boolean AS detail_bold,
       NULL::integer AS target_count,
       NULL::text AS focus_name,
       NULL::character varying(20) AS gives_text,
       NULL::text AS dialog_name,
       NULL::text AS free_text,
       NULL::text AS together,
       NULL::character varying(5) AS down_level,
       NULL::character varying(5) AS level,
       NULL::integer AS priority,
       NULL::character varying(7) AS table_name,
       NULL::text AS layout,
       row_number() OVER (ORDER BY f.id) AS sort
  FROM active AS f
UNION ALL
-- 每一個軟體最近那一次專注怎麼調的：下次專注它照這一份帶出來
SELECT 'last', l.id, lower(l.exe_path), l.exe_path, NULL, coalesce(l.give_cpu, true), coalesce(l.give_mem, true), coalesce(l.give_net, false), l.focus_priority, l.give_priority,
       coalesce(up.level, '高'), coalesce(down.level, '在標準以下'), l.cpu_cap, l.net_limit,
       coalesce(l.cpu_cap::text, ''),
       coalesce(CASE WHEN l.net_limit = trunc(l.net_limit) THEN trunc(l.net_limit)::text ELSE l.net_limit::text END, '10'),
       CASE WHEN l.net_limit IS NULL THEN 'block' ELSE 'limit' END,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       0
  FROM latest AS l
  LEFT JOIN level AS up ON up.priority = coalesce(l.focus_priority, 128)
  LEFT JOIN level AS down ON down.priority = coalesce(l.give_priority, 16384)
UNION ALL
-- 每一個軟體最近那一次專注的排除項目：row_key 是那一個軟體
SELECT 'exclude', e.id, lower(l.exe_path), e.exe_path, e.focus_id, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       e.id
  FROM latest AS l
  JOIN monitor.monitor AS e ON e.type = 'exclude' AND e.focus_id = l.id
UNION ALL
-- 調過、還不用改回去的每一筆：row_key 是還在跑的那一個軟體（HelixStudio 重開後第一次量，它現在的程序都當作調過）
SELECT 'adjust', a.id, p.key, a.exe_path, a.focus_id, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       a.priority_from, a.priority_to, a.affinity_from, a.affinity_to, a.capped, a.blocked, a.throttled, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       a.id
  FROM adjusted AS a
  LEFT JOIN program AS p ON NOT p.stopped AND lower(p.ident) = lower(a.exe_path)
 WHERE NOT a.undo
UNION ALL
-- 要改回去的每一筆：row_key 是還在跑的那一個軟體；set_now 是這一刻正在調它（例：讓出的變成專注的），優先順序與核心不改回去
SELECT 'undo', a.id, p.key, a.exe_path, a.focus_id, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       coalesce(a.priority_from, 32), a.priority_to, a.affinity_from, a.affinity_to, a.capped, a.blocked, a.throttled,
       p.key IS NOT NULL AND EXISTS (SELECT 1 FROM role AS x WHERE x.key = p.key AND (x.priority_to IS NOT NULL OR x.spare)),
       NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       a.id
  FROM adjusted AS a
  LEFT JOIN program AS p ON NOT p.stopped AND lower(p.ident) = lower(a.exe_path)
 WHERE a.undo
UNION ALL
-- 這一刻要調的每一個軟體與調成哪一種
SELECT 'role', NULL, r.key, r.ident, r.focus_id, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, r.net_limit, NULL, NULL, NULL,
       r.priority_from, r.priority_to, NULL, NULL,
       r.cap_on AND NOT r.held_capped,
       r.block_on AND NOT r.held_blocked,
       r.net_limit IS NOT NULL AND NOT r.held_throttled,
       NULL, r.main, r.spare, r.cap_on, r.trim, r.held, r.role,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       r.at
  FROM role AS r
UNION ALL
-- 要寫回去的事：開始沒有回應、恢復回應或停止了、專注的那一個停止了（它那一次專注結束）；只在交了量到的軟體時算
SELECT 'due', NULL, d.row_key, d.exe_path, d.focus_id, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       d.write_type, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       d.sort
  FROM (SELECT p.key AS row_key, p.ident AS exe_path, NULL::integer AS focus_id, 'hang'::character varying(7) AS write_type, p.at AS sort
          FROM program AS p
         WHERE NOT p.stopped
           AND p.hung
           AND NOT EXISTS (SELECT 1 FROM opened AS h WHERE lower(h.exe_path) = lower(p.ident))
        UNION ALL
        SELECT p.key, h.exe_path, NULL, CASE WHEN p.key IS NULL THEN 'stop' ELSE 'recover' END, 1000000000 + h.id
          FROM opened AS h
          LEFT JOIN program AS p ON NOT p.stopped AND lower(p.ident) = lower(h.exe_path)
         WHERE p.key IS NULL OR NOT p.hung
        UNION ALL
        SELECT NULL, NULL, f.id, 'unfocus', 2000000000 + f.id
          FROM active AS f
         WHERE NOT EXISTS (SELECT 1 FROM target AS t WHERE t.focus_id = f.id)) AS d
 CROSS JOIN ask AS q
 WHERE q.measured
UNION ALL
-- 沒有回應、還在跑的每一個：卡最久的在前；從幾點開始（Windows 等 5 秒沒處理訊息才說它沒有回應，所以是說的那一刻往前 5 秒）、一共幾支
SELECT 'hang', s.id, s.key, s.exe_path, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL,
       to_char(s.created_at - interval '5 seconds', 'HH24:MI:SS'),
       (SELECT count(*) FROM shown)::integer,
       CASE WHEN (SELECT count(*) FROM shown) > 1 THEN '等 ' || (SELECT count(*) FROM shown) || ' 支沒有回應' ELSE '沒有回應' END,
       EXISTS (SELECT 1 FROM active AS f WHERE lower(f.exe_path) = lower(s.ident)),
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL,
       CASE WHEN cardinality(m.words) <= 1 THEN coalesce(m.words[1], '') ELSE array_to_string(m.words[1:cardinality(m.words) - 1], '、') || '與' || m.words[cardinality(m.words)] END,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       row_number() OVER (ORDER BY s.created_at, s.id)
  FROM shown AS s
 CROSS JOIN summary AS m
UNION ALL
-- 每一個軟體在清單、右邊、右鍵選單上的狀態
SELECT 'program', NULL, s.key, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL,
       s.focused,
       s.state,
       s.state_ink,
       s.focused AND NOT s.stopped,
       CASE WHEN s.focused THEN '取消專注' ELSE '專注…' END,
       CASE WHEN s.stopped THEN '已停止'
            WHEN NOT q.admin THEN '要系統管理員權限'
            WHEN s.focused THEN s.give_text
            WHEN s.state LIKE '讓給 %' THEN s.state
            ELSE '' END,
       CASE WHEN s.state = '執行中' THEN '' ELSE s.state END,
       CASE WHEN s.stopped THEN s.state_ink WHEN s.focused THEN 'Accent' ELSE 'TextMuted' END,
       s.stopped OR s.focused,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       s.at
  FROM state AS s
 CROSS JOIN ask AS q
UNION ALL
-- 整份一列：其他軟體合起來怎麼讓、專注中還在跑的有幾個、專注的名字、讓出的；開著對話框時要專注的那一個的名字、和誰一起專注、排除項目的名字、其他軟體的優先順序（不比它低時落到它下一階）
SELECT 'total', NULL, NULL, NULL, NULL, NULL, g.give_mem, NULL, NULL, g.give_priority, NULL, NULL, g.cpu_cap, g.net_limit, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, g.blocked, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       g.target_count,
       m.focus_name,
       CASE WHEN cardinality(m.words) <= 1 THEN coalesce(m.words[1], '') ELSE array_to_string(m.words[1:cardinality(m.words) - 1], '、') || '與' || m.words[cardinality(m.words)] END,
       coalesce((SELECT p.name FROM program AS p WHERE p.key = q.draft_key LIMIT 1), regexp_replace(regexp_replace(q.draft_key, '^.*[\\/]', ''), '\.[^.]*$', '')),
       m.free_text,
       CASE WHEN EXISTS (SELECT 1 FROM active) AND NOT EXISTS (SELECT 1 FROM active AS f WHERE lower(f.exe_path) = lower(q.draft_key))
            THEN '；和 ' || m.focus_name || ' 一起專注' ELSE '' END,
       CASE WHEN coalesce(dn.sort, 0) <= coalesce(up.sort, 0)
            THEN (SELECT l.level FROM level AS l WHERE l.sort = least(coalesce(up.sort, 0) + 1, 6))
            ELSE q.draft_down END,
       NULL, NULL, NULL, NULL,
       0
  FROM ask AS q
 CROSS JOIN giving AS g
 CROSS JOIN summary AS m
  LEFT JOIN level AS up ON up.level = q.draft_up
  LEFT JOIN level AS dn ON dn.level = q.draft_down
UNION ALL
-- 優先順序的六階：專注時照選的字寫進 Windows 的值；row_key 是字
SELECT 'level', NULL, l.level, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       l.level, l.priority, NULL, NULL,
       l.sort
  FROM level AS l
UNION ALL
-- 開著對話框時，其他軟體可以選的階：只有比專注的那一支低的
SELECT 'lower', NULL, l.level, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       l.level, l.priority, NULL, NULL,
       l.sort
  FROM level AS l
 CROSS JOIN ask AS q
  LEFT JOIN level AS up ON up.level = q.draft_up
 WHERE q.drafting
   AND l.sort > coalesce(up.sort, 0)
UNION ALL
-- 每一張表最新的那一份版面：row_key 是哪一張表
SELECT * FROM (
    SELECT DISTINCT ON (l.table_name) 'layout'::character varying(12), l.id, l.table_name::character varying(32767), NULL::character varying(32767), NULL::integer,
           NULL::boolean, NULL::boolean, NULL::boolean, NULL::integer, NULL::integer, NULL::character varying(5), NULL::character varying(5), NULL::integer, NULL::numeric(5,1),
           NULL::character varying(3), NULL::character varying(7), NULL::character varying(5),
           NULL::integer, NULL::integer, NULL::bigint, NULL::bigint, NULL::boolean, NULL::boolean, NULL::boolean, NULL::boolean,
           NULL::boolean, NULL::boolean, NULL::boolean, NULL::boolean, NULL::boolean, NULL::character varying(60),
           NULL::character varying(7), NULL::character varying(8), NULL::integer, NULL::character varying(20), NULL::boolean,
           NULL::text, NULL::character varying(7), NULL::boolean, NULL::character varying(4), NULL::text, NULL::text, NULL::character varying(9), NULL::boolean,
           NULL::integer, NULL::text, NULL::character varying(20), NULL::text, NULL::text, NULL::text, NULL::character varying(5),
           NULL::character varying(5), NULL::integer,
           l.table_name, l.layout, 0::bigint
      FROM monitor.monitor AS l
     WHERE l.type = 'layout'
     ORDER BY l.table_name, l.id DESC) AS newest
 ORDER BY type, sort;

\if :invoker
-- 用查詢的人自己的權限讀表（列級安全照查詢的人算）；PostgreSQL 15 之前沒有這個選項
ALTER VIEW monitor.vw_monitor SET (security_invoker = true);
\endif

-- 程式帳號（helix_app）讀這一支
GRANT SELECT ON monitor.vw_monitor TO helix_app;

COMMENT ON VIEW monitor.vw_monitor IS '軟體監控：focus 現在專注的每一次；last 每一個軟體最近那一次專注怎麼調的；exclude 那一次專注的排除項目；adjust 調過、還不用改回去的改動；undo 要改回去的改動；role 這一刻要調的每一個軟體；due 要寫回去的事（開始沒有回應、恢復、停止、專注結束）；hang 現在沒有回應、還在跑的每一個，卡最久的在前；program 每一個軟體的狀態；total 整份一列（合起來怎麼讓、專注的名字、對話框）；level 優先順序的六階；lower 對話框上其他軟體可以選的階；layout 每一張表最新的版面。量到的軟體與對話框上選的由軟體監控在同一個交易裡用 set_config(''monitor.ask'', …, true) 交進來';

COMMENT ON COLUMN monitor.vw_monitor.type IS 'focus＝現在專注的一次；last＝一個軟體最近那一次專注；exclude＝last 那一次的一個排除項目；adjust＝一筆還不用改回去的改動；undo＝一筆要改回去的改動；role＝一個這一刻要調的軟體；due＝一件要寫回去的事；hang＝一個沒有回應的軟體；program＝一個軟體的狀態；total＝整份一列；level＝優先順序的一階；lower＝對話框上其他軟體可以選的一階；layout＝一張表的版面';

COMMENT ON COLUMN monitor.vw_monitor.id IS '[focus][last][exclude][adjust][undo][hang][layout] monitor 那一列的流水號；寫 unfocus、restore 時照它指回去';

COMMENT ON COLUMN monitor.vw_monitor.row_key IS '[focus][last][exclude] 那一個軟體的路徑小寫（exclude 是專注的那一個）；[adjust][undo] 還在跑的那一個軟體的 key，沒在跑是空的；[role][due][hang][program] 量到的那一個軟體的 key；[level][lower] 那一階的字；[layout] 哪一張表';

COMMENT ON COLUMN monitor.vw_monitor.exe_path IS '[focus][last][exclude][adjust][undo][hang] 軟體的完整路徑；[role] 寫進 adjust 的那個字；[due] 開始沒有回應、恢復、停止的那一個軟體';

COMMENT ON COLUMN monitor.vw_monitor.focus_id IS '[exclude][adjust][undo] 哪一次專注的：focus 那一列的 id；[role] 記改動時指回的那一次專注（專注的那一個是它自己的，讓出的是先專注的那一次）；[due] 要結束的那一次專注';

COMMENT ON COLUMN monitor.vw_monitor.give_cpu IS '[focus][last] 其他軟體讓出 CPU、磁碟';

COMMENT ON COLUMN monitor.vw_monitor.give_mem IS '[focus][last] 其他軟體沒在用的記憶體還給系統；[total] 有一個專注勾了';

COMMENT ON COLUMN monitor.vw_monitor.give_net IS '[focus][last] 其他軟體讓出網路（封鎖連線或上傳頻寬上限）';

COMMENT ON COLUMN monitor.vw_monitor.focus_priority IS '[focus][last] 專注的那一支調成的 Windows 優先順序類別值；空的照「高」';

COMMENT ON COLUMN monitor.vw_monitor.give_priority IS '[focus][last] 其他軟體調成的 Windows 優先順序類別值；空的照「在標準以下」；[total] 勾了 CPU、磁碟的專注裡最低的那一階，沒有是空的';

COMMENT ON COLUMN monitor.vw_monitor.focus_level IS '[last] 專注的那一支的優先順序，照工作管理員的字';

COMMENT ON COLUMN monitor.vw_monitor.give_level IS '[last] 其他軟體的優先順序，照工作管理員的字';

COMMENT ON COLUMN monitor.vw_monitor.cpu_cap IS '[focus][last] 其他軟體的 CPU 使用率上限 %，空的是不限制；[total] 合起來最小的上限，0 是不限制';

COMMENT ON COLUMN monitor.vw_monitor.net_limit IS '[focus][last] 其他軟體的上傳頻寬上限 MB/s，空的是封鎖連線；[total] 合起來最小的上限，封鎖或沒有讓出網路是空的；[role] 要加的上傳頻寬上限';

COMMENT ON COLUMN monitor.vw_monitor.cap_text IS '[last] 對話框上的 CPU 使用率上限；空字串是不限制';

COMMENT ON COLUMN monitor.vw_monitor.limit_text IS '[last] 對話框上的上傳頻寬上限（整數不帶小數點）；封鎖連線時是預設的 10';

COMMENT ON COLUMN monitor.vw_monitor.net_mode IS '[last] 對話框上其他軟體的網路：block 封鎖連線、limit 上傳頻寬上限';

COMMENT ON COLUMN monitor.vw_monitor.priority_from IS '[adjust] 改之前的 Windows 優先順序類別值；[undo] 改回去的值，改之前沒記到的照「標準」；[role] 同一個軟體這一刻要改回去的那一筆改之前的值（記成這一次改之前的），沒有是空的';

COMMENT ON COLUMN monitor.vw_monitor.priority_to IS '[adjust][undo] 改之後的 Windows 優先順序類別值，沒改是空的；[role] 要調成的值，不調優先順序是空的';

COMMENT ON COLUMN monitor.vw_monitor.affinity_from IS '[adjust][undo] 改之前可以用哪幾顆核心；沒改是空的';

COMMENT ON COLUMN monitor.vw_monitor.affinity_to IS '[adjust][undo] 改之後可以用哪幾顆核心；沒改是空的';

COMMENT ON COLUMN monitor.vw_monitor.capped IS '[adjust][undo] 放進了 CPU 使用率上限；[role] 這一次要記它放進了上限（還沒記過）';

COMMENT ON COLUMN monitor.vw_monitor.blocked IS '[adjust][undo] 替它加了不准連網路的防火牆規則；[role] 要替它加（還沒加過）；[total] 有一個專注是封鎖連線';

COMMENT ON COLUMN monitor.vw_monitor.throttled IS '[adjust][undo] 替它加了上傳頻寬上限的 QoS 原則；[role] 要替它加（還沒加過）';

COMMENT ON COLUMN monitor.vw_monitor.set_now IS '[undo] 這一刻正在調它（例：讓出的變成專注的）：優先順序與核心不改回去';

COMMENT ON COLUMN monitor.vw_monitor.main IS '[role] 它就是專注的那一個；否則是讓給專注的';

COMMENT ON COLUMN monitor.vw_monitor.spare IS '[role] 保留 1 顆核心（專注的那一個、這台不只 1 顆核心）';

COMMENT ON COLUMN monitor.vw_monitor.cap_on IS '[role] 放進 CPU 使用率上限';

COMMENT ON COLUMN monitor.vw_monitor.trim IS '[role] 沒在用的記憶體還給系統';

COMMENT ON COLUMN monitor.vw_monitor.held IS '[role] 已經有一筆還不用改回去的改動：不再記一整筆，只補記這一次新加的上限、防火牆規則、QoS 原則';

COMMENT ON COLUMN monitor.vw_monitor.role IS '[role] 調成哪一種（專注或讓出、優先順序、核心、上限、記憶體）：同一種已經調過的程序不再調';

COMMENT ON COLUMN monitor.vw_monitor.write_type IS '[due] 要寫進 monitor 的 type：hang、recover、stop、unfocus';

COMMENT ON COLUMN monitor.vw_monitor.since_text IS '[hang] 從幾點開始沒有回應（HH:mm:ss，台北）：Windows 等 5 秒沒處理訊息才說它沒有回應，所以是說的那一刻往前 5 秒';

COMMENT ON COLUMN monitor.vw_monitor.hang_count IS '[hang] 現在一共幾支沒有回應、還在跑';

COMMENT ON COLUMN monitor.vw_monitor.tail IS '[hang] 名稱後面的字：沒有回應、等 N 支沒有回應';

COMMENT ON COLUMN monitor.vw_monitor.focused IS '[hang][program] 正在專注它';

COMMENT ON COLUMN monitor.vw_monitor.state IS '[program] 執行中、專注中、讓給 X、已停止（· 成功、· 失敗（結束代碼 N））';

COMMENT ON COLUMN monitor.vw_monitor.state_ink IS '[program] 狀態的顏色：平台的顏色名稱（Accent、Success、Danger）；空的是跟著那一列';

COMMENT ON COLUMN monitor.vw_monitor.state_bold IS '[program] 狀態寫粗體：專注中';

COMMENT ON COLUMN monitor.vw_monitor.focus_text IS '[program] 右鍵選單第一項：專注…、取消專注';

COMMENT ON COLUMN monitor.vw_monitor.focus_value IS '[program] 右邊專注那一行右邊的字：已停止、要系統管理員權限、專注時其他軟體讓出的、讓給 X；空的寫「—」';

COMMENT ON COLUMN monitor.vw_monitor.state_extra IS '[program] 右邊狀態那一行「執行中」前面的字：專注中、讓給 X；執行中是空的';

COMMENT ON COLUMN monitor.vw_monitor.detail_ink IS '[program] 右邊狀態那一行的顏色：停止了照結束代碼、專注中 Accent、其他 TextMuted';

COMMENT ON COLUMN monitor.vw_monitor.detail_bold IS '[program] 右邊狀態那一行寫粗體：已停止、專注中';

COMMENT ON COLUMN monitor.vw_monitor.target_count IS '[total] 專注中、還在跑的有幾個';

COMMENT ON COLUMN monitor.vw_monitor.focus_name IS '[total] 專注的名字：兩支以內寫名字，再多寫第一支加總數';

COMMENT ON COLUMN monitor.vw_monitor.gives_text IS '[hang][total] 專注時其他軟體讓出的，照全部勾的合起來，最後一樣用「與」接（例：CPU、磁碟與記憶體）';

COMMENT ON COLUMN monitor.vw_monitor.dialog_name IS '[total] 對話框上要專注的那一個的名稱';

COMMENT ON COLUMN monitor.vw_monitor.free_text IS '[total] 對話框上排除項目的名字：兩支以內寫名字，再多寫第一支加總數；沒有寫「沒有」';

COMMENT ON COLUMN monitor.vw_monitor.together IS '[total] 對話框標題下那一句的最後：已經有別的專注時寫「；和 X 一起專注」，否則是空字串';

COMMENT ON COLUMN monitor.vw_monitor.down_level IS '[total] 對話框上其他軟體的優先順序：不比專注的那一支低時落到它下一階';

COMMENT ON COLUMN monitor.vw_monitor.level IS '[level][lower] 工作管理員「設定優先順序」上的字';

COMMENT ON COLUMN monitor.vw_monitor.priority IS '[level][lower] 那一階的 Windows 優先順序類別值';

COMMENT ON COLUMN monitor.vw_monitor.table_name IS '[layout] 哪一張表：program、net';

COMMENT ON COLUMN monitor.vw_monitor.layout IS '[layout] 共用表格的版面（JSON），原樣交回表格';

COMMENT ON COLUMN monitor.vw_monitor.sort IS '[focus] 先專注的是 1；[exclude][adjust][undo] 照記的先後；[role][program] 照交進來的先後；[due] 開始沒有回應、恢復或停止、專注結束依序；[hang] 卡最久的是 1；[level][lower] 高到低';
