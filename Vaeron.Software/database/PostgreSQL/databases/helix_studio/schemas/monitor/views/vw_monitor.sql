-- 軟體監控：從發生過的事算出現在的樣子
-- focus 現在專注的每一個（可以同時好幾個，先專注的在前）；last 每一個軟體最近那一次專注怎麼調的（下次專注它照這一份帶出來）；exclude 這兩種專注的每一個排除項目；
-- adjust 還沒改回去的每一筆（undo：專注的那一個自己的，是它那一次專注結束了；讓給專注的，是專注全部都沒了、它自己變成專注的、或專注把它排除了）；
-- hang 現在沒有回應的每一個（卡最久的在前）、從幾點開始、一共幾支；layout 每一張表最新的那一份版面
CREATE VIEW monitor.vw_monitor AS
WITH active AS (
    SELECT f.*
      FROM monitor.monitor AS f
     WHERE f.type = 'focus'
       AND NOT EXISTS (SELECT 1 FROM monitor.monitor AS u WHERE u.type = 'unfocus' AND u.focus_id = f.id)
), latest AS (
    SELECT DISTINCT ON (lower(f.exe_path)) f.*
      FROM monitor.monitor AS f
     WHERE f.type = 'focus'
     ORDER BY lower(f.exe_path), f.id DESC
)
SELECT 'focus'::character varying(7) AS type,
       f.id,
       f.exe_path,
       NULL::integer AS focus_id,
       f.give_cpu,
       f.give_mem,
       f.give_net,
       f.focus_priority,
       f.give_priority,
       monitor.monitor_level(coalesce(f.focus_priority, 128)) AS focus_level,
       monitor.monitor_level(coalesce(f.give_priority, 16384)) AS give_level,
       f.cpu_cap,
       f.net_limit,
       NULL::integer AS priority_from,
       NULL::integer AS priority_to,
       NULL::bigint AS affinity_from,
       NULL::bigint AS affinity_to,
       NULL::boolean AS capped,
       NULL::boolean AS blocked,
       NULL::boolean AS throttled,
       NULL::boolean AS undo,
       NULL::character varying(8) AS since_text,
       NULL::integer AS hang_count,
       NULL::character varying(7) AS table_name,
       NULL::text AS layout,
       row_number() OVER (ORDER BY f.id) AS sort
  FROM active AS f
UNION ALL
SELECT 'last', l.id, l.exe_path, NULL, l.give_cpu, l.give_mem, l.give_net, l.focus_priority, l.give_priority,
       monitor.monitor_level(coalesce(l.focus_priority, 128)), monitor.monitor_level(coalesce(l.give_priority, 16384)), l.cpu_cap, l.net_limit,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 0
  FROM latest AS l
UNION ALL
SELECT 'exclude', e.id, e.exe_path, e.focus_id, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, e.id
  FROM monitor.monitor AS e
 WHERE e.type = 'exclude'
   AND (EXISTS (SELECT 1 FROM active AS f WHERE f.id = e.focus_id) OR EXISTS (SELECT 1 FROM latest AS l WHERE l.id = e.focus_id))
UNION ALL
SELECT 'adjust', a.id, a.exe_path, a.focus_id, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       a.priority_from, a.priority_to, a.affinity_from, a.affinity_to, a.capped, a.blocked, a.throttled,
       CASE WHEN lower(a.exe_path) = lower(af.exe_path)
            THEN EXISTS (SELECT 1 FROM monitor.monitor AS u WHERE u.type = 'unfocus' AND u.focus_id = a.focus_id)
            ELSE NOT EXISTS (SELECT 1 FROM active AS f)
              OR EXISTS (SELECT 1 FROM active AS f WHERE lower(f.exe_path) = lower(a.exe_path))
              OR EXISTS (SELECT 1 FROM active AS f JOIN monitor.monitor AS e ON e.type = 'exclude' AND e.focus_id = f.id WHERE lower(e.exe_path) = lower(a.exe_path))
       END,
       NULL, NULL, NULL, NULL, 0
  FROM monitor.monitor AS a
  JOIN monitor.monitor AS af ON af.id = a.focus_id
 WHERE a.type = 'adjust'
   AND NOT EXISTS (SELECT 1 FROM monitor.monitor AS r WHERE r.type = 'restore' AND r.adjust_id = a.id)
UNION ALL
SELECT 'hang', h.id, h.exe_path, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       to_char(h.created_at - interval '5 seconds', 'HH24:MI:SS')::character varying(8),
       (count(*) OVER ())::integer,
       NULL, NULL,
       row_number() OVER (ORDER BY h.created_at, h.id)
  FROM monitor.monitor AS h
 WHERE h.type = 'hang'
   AND NOT EXISTS (SELECT 1 FROM monitor.monitor AS e WHERE e.type IN ('recover', 'stop') AND lower(e.exe_path) = lower(h.exe_path) AND e.id > h.id)
UNION ALL
SELECT * FROM (
    SELECT DISTINCT ON (l.table_name) 'layout'::character varying(7), l.id, NULL::character varying(32767), NULL::integer, NULL::boolean, NULL::boolean, NULL::boolean,
           NULL::integer, NULL::integer, NULL::character varying(5), NULL::character varying(5), NULL::integer, NULL::numeric(5,1),
           NULL::integer, NULL::integer, NULL::bigint, NULL::bigint, NULL::boolean, NULL::boolean, NULL::boolean, NULL::boolean,
           NULL::character varying(8), NULL::integer, l.table_name, l.layout, 0::bigint
      FROM monitor.monitor AS l
     WHERE l.type = 'layout'
     ORDER BY l.table_name, l.id DESC) AS newest
 ORDER BY type, sort;

COMMENT ON VIEW monitor.vw_monitor IS '軟體監控：focus 現在專注的每一個；last 每一個軟體最近那一次專注怎麼調的；exclude 那幾次專注的排除項目；adjust 還沒改回去的每一筆改動；hang 現在沒有回應的每一個，卡最久的在前；layout 每一張表最新的那一份版面';

COMMENT ON COLUMN monitor.vw_monitor.type IS 'focus＝現在專注的一個（可以同時好幾個）；last＝一個軟體最近那一次專注；exclude＝一次專注的一個排除項目；adjust＝一筆還沒改回去的改動；hang＝一個現在沒有回應的軟體；layout＝一張表現在的版面';

COMMENT ON COLUMN monitor.vw_monitor.id IS '[focus][last][exclude][adjust][hang][layout] monitor 那一列的流水號；寫 unfocus、restore 時照它指回去';

COMMENT ON COLUMN monitor.vw_monitor.exe_path IS '[focus][last][exclude][adjust][hang] 軟體的完整路徑';

COMMENT ON COLUMN monitor.vw_monitor.focus_id IS '[exclude][adjust] 哪一次專注的：focus（或 last）那一列的 id';

COMMENT ON COLUMN monitor.vw_monitor.give_cpu IS '[focus][last] 其他軟體讓出 CPU、磁碟';

COMMENT ON COLUMN monitor.vw_monitor.give_mem IS '[focus][last] 其他軟體沒在用的記憶體還給系統';

COMMENT ON COLUMN monitor.vw_monitor.give_net IS '[focus][last] 其他軟體讓出網路（封鎖連線或上傳頻寬上限）';

COMMENT ON COLUMN monitor.vw_monitor.focus_priority IS '[focus][last] 專注的那一支調成的 Windows 優先順序類別值；空的照「高」';

COMMENT ON COLUMN monitor.vw_monitor.give_priority IS '[focus][last] 其他軟體調成的 Windows 優先順序類別值；空的照「在標準以下」';

COMMENT ON COLUMN monitor.vw_monitor.focus_level IS '[focus][last] 專注的那一支的優先順序，照工作管理員的字（即時、高、在標準以上、標準、在標準以下）';

COMMENT ON COLUMN monitor.vw_monitor.give_level IS '[focus][last] 其他軟體的優先順序，照工作管理員的字';

COMMENT ON COLUMN monitor.vw_monitor.cpu_cap IS '[focus][last] 其他軟體的 CPU 使用率上限 %；空的是不限制';

COMMENT ON COLUMN monitor.vw_monitor.net_limit IS '[focus][last] 其他軟體的上傳頻寬上限 MB/s；空的是封鎖連線';

COMMENT ON COLUMN monitor.vw_monitor.priority_from IS '[adjust] 改之前的 Windows 優先順序類別值';

COMMENT ON COLUMN monitor.vw_monitor.priority_to IS '[adjust] 改之後的 Windows 優先順序類別值；沒改優先順序是空的';

COMMENT ON COLUMN monitor.vw_monitor.affinity_from IS '[adjust] 改之前可以用哪幾顆核心；沒改是空的';

COMMENT ON COLUMN monitor.vw_monitor.affinity_to IS '[adjust] 改之後可以用哪幾顆核心；沒改是空的';

COMMENT ON COLUMN monitor.vw_monitor.capped IS '[adjust] 放進了 CPU 使用率上限';

COMMENT ON COLUMN monitor.vw_monitor.blocked IS '[adjust] 替它加了不准連網路的防火牆規則';

COMMENT ON COLUMN monitor.vw_monitor.throttled IS '[adjust] 替它加了上傳頻寬上限的 QoS 原則';

COMMENT ON COLUMN monitor.vw_monitor.undo IS '[adjust] 要改回去：專注的那一個自己的，是它那一次專注結束了；讓給專注的，是專注全部都沒了、它自己變成專注的、或專注把它排除了';

COMMENT ON COLUMN monitor.vw_monitor.since_text IS '[hang] 從幾點開始沒有回應（HH:mm:ss，台北）：Windows 等 5 秒沒處理訊息才說它沒有回應，所以是說的那一刻往前 5 秒';

COMMENT ON COLUMN monitor.vw_monitor.hang_count IS '[hang] 現在一共幾支沒有回應';

COMMENT ON COLUMN monitor.vw_monitor.table_name IS '[layout] 哪一張表：program、net';

COMMENT ON COLUMN monitor.vw_monitor.layout IS '[layout] 共用表格的版面（JSON），原樣交回表格';

COMMENT ON COLUMN monitor.vw_monitor.sort IS '[focus] 先專注的是 1；[exclude] 照加的先後；[hang] 卡最久的是 1';

-- 程式帳號（helix_app）讀這一支
GRANT SELECT ON monitor.vw_monitor TO helix_app;
