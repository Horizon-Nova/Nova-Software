-- 封存這個主題讀的每一樣東西：封存資料夾、該封存的月份（檔名與內容）、封存資料夾裡的每一個檔、日期範圍讀不到的月份、設定頁「已封存」那一行；同一主題的不同東西用 type 區分
-- 封存資料夾在哪裡、資料夾裡有哪些檔、連不連得到、畫面的日期範圍，資料庫看不到：平台查之前在同一個交易裡用 set_config('archive.ask', JSON, true) 交進來
--   {"folder": "C:\\ProgramData\\HelixStudio\\封存", "reachable": true, "files": [{"name": "2025-12.json.gz", "bytes": 1234}], "from": "2025-11-01", "to": null}
--   封存資料夾是設定的 archiveDir 現在的值：平台照 setting.vw_setting 讀好交進來（vw_setting 要讀這一支的「已封存」，這裡不回頭讀設定）
-- 封存過的月份 = 記下封存好的（archive 的 month）與資料夾裡照檔名認得出月份的檔（資料庫重建過也認得）
-- 該封存的月份：過完的月份還留在資料庫、現在的樣子也不再要用的列（每個主題自己的 {主題}_archive_rows() 決定）；那個月封存過就寫成下一個檔，檔裡的列與 row_ids 一一對上
CREATE VIEW archive.vw_archive AS
WITH ask AS (
    SELECT coalesce(nullif(current_setting('archive.ask', true), '')::jsonb, '{}'::jsonb) AS a),
folder AS (
    -- 封存資料夾：交進來的設定值，尾端不帶 \
    SELECT rtrim(coalesce(a ->> 'folder', ''), chr(92))::character varying(32767) AS path
      FROM ask),
span AS (
    SELECT nullif(a ->> 'from', '')::date AS lo,
           nullif(a ->> 'to', '')::date AS hi,
           coalesce((a ->> 'reachable')::boolean, false) AS reachable
      FROM ask),
present AS (
    -- 資料夾裡照檔名認得出月份的每一個檔
    SELECT f ->> 'name' AS file_name,
           (f ->> 'bytes')::bigint AS bytes,
           to_date(substring(f ->> 'name' FROM '^(\d{4}-\d{2})'), 'YYYY-MM') AS month
      FROM ask
     CROSS JOIN LATERAL jsonb_array_elements(coalesce(ask.a -> 'files', '[]'::jsonb)) AS f
     WHERE (f ->> 'name') ~* '^\d{4}-\d{2}(-\d+)?\.json\.gz$'),
files AS (
    -- 每一個封存檔：記下過的與資料夾裡有的接在一起，同一個檔名一列；在不在資料夾、日期範圍涵蓋到沒有
    SELECT coalesce(m.month, p.month) AS month,
           coalesce(m.file_name, p.file_name)::character varying(255) AS file_name,
           m.records,
           coalesce(p.bytes, m.bytes) AS bytes,
           s.reachable AND p.file_name IS NOT NULL AS present,
           (s.lo IS NULL OR coalesce(m.month, p.month) + interval '1 month' > s.lo)
             AND (s.hi IS NULL OR coalesce(m.month, p.month) <= s.hi) AS covered
      FROM (SELECT one.month, one.file_name, one.records, one.bytes FROM archive.archive AS one WHERE one.type = 'month') AS m
      FULL JOIN present AS p ON lower(p.file_name) = lower(m.file_name)
     CROSS JOIN span AS s),
lost AS (
    -- 日期範圍涵蓋到、卻讀不到檔的月份（資料夾連不到就是每一個月）
    SELECT DISTINCT f.month FROM files AS f WHERE f.covered AND NOT f.present),
gone AS (
    -- 封存過、卻讀不到檔的每一個月，不看日期範圍：畫面的選日期裡那個月不能點
    SELECT DISTINCT f.month FROM files AS f WHERE NOT f.present),
kept AS (
    -- 資料夾裡還在的月份：設定頁「已封存」數它
    SELECT min(f.month) AS lo, max(f.month) AS hi, count(DISTINCT f.month) AS months, sum(f.bytes) AS bytes
      FROM files AS f
     WHERE f.present),
due_tables AS (
    -- 該封存的：已經過完的月份還留在資料庫、現在的樣子也不再要用的紀錄（archive.archive_rows 問每一個主題），一個月一個主題一個陣列；同一個月之前封存過，這一次寫進下一個檔
    SELECT r.month, r.table_name, jsonb_agg(r.record ORDER BY r.id) AS rows, jsonb_agg(r.id ORDER BY r.id) AS ids, count(*) AS records
      FROM archive.archive_rows() AS r
     GROUP BY r.month, r.table_name),
due AS (
    SELECT d.month, jsonb_object_agg(d.table_name, d.rows) AS content, jsonb_object_agg(d.table_name, d.ids) AS row_ids, sum(d.records)::integer AS records,
           (SELECT count(*) FROM archive.archive AS one WHERE one.type = 'month' AND one.month = d.month) AS before
      FROM due_tables AS d
     GROUP BY d.month)
SELECT 'total'::character varying(5) AS type,
       fo.path AS folder,
       NULL::date AS month,
       NULL::character varying(7) AS month_text,
       NULL::character varying(255) AS file_name,
       NULL::character varying(32767) AS path,
       NULL::integer AS records,
       NULL::jsonb AS content,
       NULL::jsonb AS row_ids,
       NULL::boolean AS present,
       NULL::boolean AS covered,
       (SELECT CASE count(*)
                    WHEN 0 THEN ''
                    WHEN 1 THEN to_char(min(l.month), 'YYYY-MM') || ' 的封存檔不在 ' || fo.path || '，那個月的紀錄列不出來'
                    ELSE to_char(min(l.month), 'YYYY-MM') || ' 等 ' || count(*) || ' 個月的封存檔不在 ' || fo.path || '，那幾個月的紀錄列不出來' END
          FROM lost AS l) AS lost_text,
       NOT s.reachable AS unreachable,
       (SELECT CASE WHEN k.months = 0 THEN '—'
                    ELSE to_char(k.lo, 'YYYY-MM') || CASE WHEN k.hi > k.lo THEN ' ～ ' || to_char(k.hi, 'YYYY-MM') ELSE '' END
                         || ' · ' || k.months || ' 個月 · '
                         || CASE WHEN k.bytes < 1024 THEN k.bytes || ' B'
                                 WHEN k.bytes < 1048576 THEN to_char(k.bytes / 1024.0, 'FM999990.0') || ' KB'
                                 WHEN k.bytes < 1073741824 THEN to_char(k.bytes / 1048576.0, 'FM999990.0') || ' MB'
                                 ELSE to_char(k.bytes / 1073741824.0, 'FM999990.0') || ' GB' END END
          FROM kept AS k)::character varying(60) AS archived_text,
       0::bigint AS sort,
       (SELECT CASE WHEN s.reachable OR count(*) = 0 THEN ''
                    WHEN min(f.month) = max(f.month) THEN '讀不到封存資料夾 ' || fo.path || '，' || to_char(min(f.month), 'YYYY-MM') || ' 的紀錄列不出來。'
                    ELSE '讀不到封存資料夾 ' || fo.path || '，' || to_char(min(f.month), 'YYYY-MM') || ' 到 ' || to_char(max(f.month), 'YYYY-MM') || ' 的紀錄列不出來。' END
          FROM files AS f) AS down_text,
       NULL::text AS reason_text
  FROM folder AS fo
 CROSS JOIN span AS s
UNION ALL
SELECT 'due', fo.path, d.month, to_char(d.month, 'YYYY-MM')::character varying(7),
       (to_char(d.month, 'YYYY-MM') || CASE WHEN d.before = 0 THEN '' ELSE '-' || (d.before + 1) END || '.json.gz')::character varying(255),
       (fo.path || chr(92) || to_char(d.month, 'YYYY-MM') || CASE WHEN d.before = 0 THEN '' ELSE '-' || (d.before + 1) END || '.json.gz')::character varying(32767),
       d.records, d.content, d.row_ids, NULL, NULL, NULL, NULL, NULL,
       row_number() OVER (ORDER BY d.month), NULL, NULL
  FROM due AS d
 CROSS JOIN folder AS fo
UNION ALL
SELECT 'file', fo.path, f.month, to_char(f.month, 'YYYY-MM')::character varying(7), f.file_name,
       (fo.path || chr(92) || f.file_name)::character varying(32767),
       f.records, NULL, NULL, f.present, f.covered, NULL, NULL, NULL,
       row_number() OVER (ORDER BY f.month, f.file_name), NULL, NULL
  FROM files AS f
 CROSS JOIN folder AS fo
UNION ALL
SELECT 'gone', fo.path, g.month, to_char(g.month, 'YYYY-MM')::character varying(7), NULL::character varying(255), NULL::character varying(32767),
       NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
       row_number() OVER (ORDER BY g.month), NULL,
       CASE WHEN s.reachable THEN to_char(g.month, 'YYYY-MM') || ' 的封存檔不在 ' || fo.path || '，這個月的紀錄列不出來'
            ELSE to_char(g.month, 'YYYY-MM') || ' 封存在 ' || fo.path || '，那個資料夾現在讀不到' END
  FROM gone AS g
 CROSS JOIN folder AS fo
 CROSS JOIN span AS s
 ORDER BY type DESC, sort;

\if :invoker
-- 用查詢的人自己的權限讀表（列級安全照查詢的人算）；PostgreSQL 15 之前沒有這個選項
ALTER VIEW archive.vw_archive SET (security_invoker = true);
\endif

-- 程式帳號（helix_app）讀這一支
GRANT SELECT ON archive.vw_archive TO helix_app;

COMMENT ON VIEW archive.vw_archive IS '封存：total 一列是封存資料夾、日期範圍讀不到的月份、資料夾讀不到時表格最上面那一條、資料夾裡還在的月份；due 一個該封存的月份一列（檔名、內容、寫進檔的每一列的流水號）；file 一個封存檔一列（記下過的與資料夾裡有的）；gone 封存過、卻讀不到檔的一個月一列（不看日期範圍）。封存資料夾、資料夾裡有哪些檔、日期範圍由平台在同一個交易裡用 set_config(''archive.ask'', …, true) 交進來';

COMMENT ON COLUMN archive.vw_archive.type IS 'total＝整份；due＝一個該封存的月份；file＝一個封存檔；gone＝封存過、卻讀不到檔的一個月';

COMMENT ON COLUMN archive.vw_archive.folder IS '封存資料夾（交進來的設定 archiveDir 現在的值，尾端不帶 \）';

COMMENT ON COLUMN archive.vw_archive.month IS '[due][file][gone] 哪一個月：那個月的第一天';

COMMENT ON COLUMN archive.vw_archive.month_text IS '[due][file][gone] 哪一個月 YYYY-MM';

COMMENT ON COLUMN archive.vw_archive.file_name IS '[due] 要寫成的檔名：YYYY-MM.json.gz，那個月封存過就接 -2、-3；[file] 檔名';

COMMENT ON COLUMN archive.vw_archive.path IS '[due][file] 檔的完整路徑：封存資料夾 \ 檔名';

COMMENT ON COLUMN archive.vw_archive.records IS '[due] 這一個月要封存幾列（每一個主題加起來）；[file] 封存時寫了幾列，資料庫沒記到的檔是空的';

COMMENT ON COLUMN archive.vw_archive.content IS '[due] 檔的內容：{"主題": [整列的 JSON, …], …}，照流水號排；平台原樣壓縮寫進檔';

COMMENT ON COLUMN archive.vw_archive.row_ids IS '[due] 檔裡每一張表的每一列的流水號：{"主題": [流水號, …], …}；平台寫好檔就原樣寫進 archive 那一列 month 的 row_ids，資料庫正好移掉這幾列';

COMMENT ON COLUMN archive.vw_archive.present IS '[file] 這個檔在封存資料夾裡（資料夾連得到，而且找得到這個檔名）';

COMMENT ON COLUMN archive.vw_archive.covered IS '[file] 交進來的日期範圍涵蓋到這個月；沒有日期範圍就是每一個月';

COMMENT ON COLUMN archive.vw_archive.lost_text IS '[total] 日期範圍涵蓋到、卻讀不到封存檔的月份，寫在表格工具列底下：「2025-12 的封存檔不在 資料夾，那個月的紀錄列不出來」，好幾個月是「2025-11 等 N 個月的封存檔不在 資料夾，那幾個月的紀錄列不出來」；都讀得到是空字串';

COMMENT ON COLUMN archive.vw_archive.unreachable IS '[total] 封存資料夾連不到：表格最上面畫 down_text 那一條，工具列底下不寫 lost_text；連得到、只是檔被刪了，lost_text 寫在工具列底下（灰字）';

COMMENT ON COLUMN archive.vw_archive.archived_text IS '[total] 設定頁「已封存」那一行：資料夾裡還在的第一個月 ～ 最後一個月 · 幾個月 · 共多大；一個都沒有是破折號';

COMMENT ON COLUMN archive.vw_archive.sort IS '同一種列的先後：[due][file][gone] 舊的月份在前';

COMMENT ON COLUMN archive.vw_archive.down_text IS '[total] 封存資料夾連不到時表格最上面那一條的標題：「讀不到封存資料夾 資料夾，第一個月 到 最後一個月 的紀錄列不出來。」（只封存過一個月寫那一個月）；連得到、或還沒封存過任何一個月是空字串';

COMMENT ON COLUMN archive.vw_archive.reason_text IS '[gone] 為什麼讀不到，寫在選日期下面：資料夾連得到是「YYYY-MM 的封存檔不在 資料夾，這個月的紀錄列不出來」，連不到是「YYYY-MM 封存在 資料夾，那個資料夾現在讀不到」';
