-- InSpecTool：從 inspec 記下的每一件事算出現在的樣子；量測頁、歸檔視窗與設定都讀這一支
-- setting 每一項設定現在的值；field 還在的每一個欄位（照順序）；program 搜尋資料夾現在的每一支量測程式（新的在上）；
-- run 每一次執行與每一筆 InSpec 自己寫入的結果（最近執行、跑完的結果、量測程式上方那一行、自動歸檔寫去哪裡）；pending 等著在歸檔視窗歸檔的每一筆（先寫入的在前）；
-- open 按下執行之後還沒收尾的每一次；prompt 每一次執行 InSpec 問的每一個提示（照問的先後）；total 一共有幾次；
-- keep 現在的樣子還要用、封存先不帶走的每一列（等著歸檔的寫入、還沒收尾的執行、標題列認得到的寫入那一次，與指向它們的事），平台的封存照 inspec.inspec_archive_rows() 讀它
-- 紀錄接上已封存的月份：這一次查詢交進來的封存列（archive.archived('inspec')）跟資料庫裡的一起算；設定、欄位、量測程式不封存，只讀資料庫
CREATE VIEW inspec.vw_inspec AS
WITH ev AS (
    -- 每一件事：資料庫裡的（kept），接上這一次查詢交進來的封存列
    SELECT i.*, true AS kept FROM inspec.inspec AS i
    UNION ALL
    SELECT a.*, false FROM jsonb_populate_recordset(NULL::inspec.inspec, archive.archived('inspec')) AS a
     WHERE NOT EXISTS (SELECT 1 FROM inspec.inspec AS t WHERE t.id = a.id)  -- 還在表裡的不接第二次
),
cfg AS (
    -- 每一項設定最後寫下的那一列
    SELECT DISTINCT ON (s.setting_key) s.id, s.setting_key, s.enabled, s.number, s.path, s.value, s.created_at
      FROM inspec.inspec AS s
     WHERE s.type = 'setting'
     ORDER BY s.setting_key, s.id DESC
),
opt AS (
    -- 算路徑、要不要蓋上結果用到的那幾項設定
    SELECT coalesce(max(c.path) FILTER (WHERE c.setting_key = 'searchFolder'), '') AS search_folder,
           coalesce(max(c.path) FILTER (WHERE c.setting_key = 'logFolder'), '') AS log_folder,
           coalesce(max(c.path) FILTER (WHERE c.setting_key = 'backupFolder'), '') AS backup_folder,
           coalesce(max(c.path) FILTER (WHERE c.setting_key = 'inputFile'), '') AS input_file,
           coalesce(bool_or(c.enabled) FILTER (WHERE c.setting_key = 'showResult'), false) AS show_result
      FROM cfg AS c
),
cols AS (
    -- 還在的每一個欄位：每一個欄位最後一次寫下的那一列，移除了的不算；position 是第幾欄（也是條碼的第幾段，前三欄是料號、批號、壓合）
    SELECT l.key, l.name, l.prompt, l.mode, l.editable, l.sort,
           (row_number() OVER (ORDER BY l.sort, l.key))::integer AS position
      FROM (SELECT DISTINCT ON (coalesce(f.ref_id, f.id)) coalesce(f.ref_id, f.id) AS key, f.name, f.prompt, f.mode, f.editable, f.sort
              FROM inspec.inspec AS f
             WHERE f.type = 'field'
             ORDER BY coalesce(f.ref_id, f.id), f.id DESC) AS l
     WHERE NOT EXISTS (SELECT 1 FROM inspec.inspec AS d WHERE d.type = 'drop' AND d.ref_id = l.key)
),
scanned AS (
    -- 搜尋資料夾現在的每一支量測程式：掃這個資料夾記下的每一個路徑最後一件事是 program（不是 gone）的
    SELECT x.id, x.path, x.file_at,
           regexp_replace(x.path, '^.*[\\/]', '') AS file_name,
           regexp_replace(x.path, '[\\/][^\\/]*$', '') AS folder
      FROM (SELECT DISTINCT ON (p.path) p.id, p.type, p.path, p.file_at
              FROM inspec.inspec AS p
              JOIN inspec.inspec AS s ON s.id = p.ref_id AND s.type = 'scan'
             CROSS JOIN opt AS o
             WHERE p.type IN ('program', 'gone')
               AND s.path = o.search_folder
             ORDER BY p.path, p.id DESC) AS x
     WHERE x.type = 'program'
),
ends AS (
    -- 每一次執行怎麼收尾：找不到 InSpec、跑完、按了停止、InSpec 跑完之前就不見、開跑後平台被關掉，與 InSpec 跳出的訊息
    SELECT e.ref_id AS run_id,
           bool_or(e.type = 'absent') AS absent,
           min(e.id) FILTER (WHERE e.type = 'finish') AS finish_id,
           min(e.created_at) FILTER (WHERE e.type = 'finish') AS finished_at,
           min(e.created_at) FILTER (WHERE e.type = 'stop') AS stopped_at,
           min(e.created_at) FILTER (WHERE e.type = 'abort') AS aborted_at,
           bool_or(e.type = 'lost') AS lost,
           string_agg(e.message, '；' ORDER BY e.id) FILTER (WHERE e.type = 'alert') AS alerts
      FROM ev AS e
     WHERE e.type IN ('absent', 'finish', 'stop', 'abort', 'lost', 'alert')
     GROUP BY e.ref_id
),
writes AS (
    -- 每一筆寫入屬於哪一次執行：InSpecTool 跑完讀回來的有寫明；InSpec 標題列是那一次的副本 run_{編號}、而且那一次還沒跑完時寫的，也是那一次的
    SELECT w.id, w.kept, w.ref_id, w.export, w.fields, w.title, coalesce(w.file_at, w.created_at) AS at,
           coalesce(w.ref_id, CASE WHEN r.id IS NOT NULL AND (n.finish_id IS NULL OR n.finish_id > w.id) THEN r.id END) AS run_id
      FROM ev AS w
      LEFT JOIN ev AS r ON r.type = 'run' AND r.id = (regexp_match(lower(coalesce(w.title, '')), '^run_(\d+)(\.iwp)?$'))[1]::integer
      LEFT JOIN ends AS n ON n.run_id = r.id
     WHERE w.type = 'write'
),
acts AS (
    -- 每一筆寫入之後的事：寫進哪一個歸檔檔、按了不歸檔、都找不到、操作員最後一次改的料號（選檔就是檔名 {料號}_{批號}.txt 的料號）、打的或選的路徑
    SELECT e.ref_id AS write_id,
           (array_agg(e.path ORDER BY e.id DESC) FILTER (WHERE e.type = 'archive'))[1] AS archive,
           bool_or(e.type = 'skip') AS skipped,
           max(e.id) FILTER (WHERE e.type = 'miss') AS miss_id,
           max(e.id) FILTER (WHERE e.type IN ('part', 'path', 'pick')) AS edit_id,
           bool_or(e.type = 'part') AS manual,
           (array_agg(CASE WHEN e.type = 'part' THEN coalesce(e.value, '')
                           ELSE regexp_replace(regexp_replace(regexp_replace(e.path, '^.*[\\/]', ''), '\.[^.]*$', ''), '_[^_]*$', '') END
                      ORDER BY e.id DESC) FILTER (WHERE e.type IN ('part', 'pick')))[1] AS part,
           (array_agg(e.path ORDER BY e.id DESC) FILTER (WHERE e.type IN ('path', 'pick')))[1] AS typed
      FROM ev AS e
     WHERE e.type IN ('archive', 'skip', 'miss', 'part', 'path', 'pick')
     GROUP BY e.ref_id
),
outcomes AS (
    -- 一次執行一列（帶它最後一筆寫入），InSpec 自己寫入、不屬於任何一次執行的一筆一列
    SELECT r.id, r.id AS run_id, x.write_id, r.created_at AS at, r.path AS program, r.fields AS run_fields, r.kept
      FROM ev AS r
      LEFT JOIN (SELECT k.run_id, max(k.id) AS write_id FROM writes AS k WHERE k.run_id IS NOT NULL GROUP BY k.run_id) AS x ON x.run_id = r.id
     WHERE r.type = 'run'
    UNION ALL
    SELECT k.id, NULL, k.id, k.at, NULL, NULL, k.kept
      FROM writes AS k
     WHERE k.run_id IS NULL
),
facts AS (
    -- 每一個結果：量測程式的檔名與它在搜尋資料夾的哪一層（InSpec 自己寫入是標題列上的名稱，搜尋資料夾找得到就用它的檔名）、怎麼收尾、歸檔的事、
    -- 每一個欄位這一次的值（照現在的欄位順序；InSpec 寫出的回答 → 按下執行時的值 → 寫入當下量測頁的值），前三欄是料號、批號、壓合，缺的是哪幾欄
    SELECT o.id, o.run_id, o.write_id, o.at, o.program, o.kept,
           coalesce(regexp_replace(o.program, '^.*[\\/]', ''), q.file_name, nullif(w.title, '')) AS program_name,
           coalesce(CASE WHEN p.search_folder <> '' AND left(lower(d.dir), length(p.search_folder)) = lower(p.search_folder)
                         THEN regexp_replace(substr(d.dir, length(p.search_folder) + 1), '^[\\/]+', '') END, '') AS program_folder,
           w.export, w.at AS written_at,
           coalesce(n.absent, false) AS absent, n.finish_id, n.stopped_at IS NOT NULL AS stopped, n.aborted_at, coalesce(n.lost, false) AS lost, n.alerts,
           coalesce(n.finished_at, n.stopped_at, n.aborted_at) AS ended_at,
           k.archive, coalesce(k.skipped, false) AS skipped, k.miss_id, k.edit_id, coalesce(k.manual, false) AS manual, k.typed,
           v.field_values, v.part, v.lot, v.press, v.lack,
           coalesce(k.part, v.part) AS manual_part,
           p.log_folder, p.backup_folder, p.input_file, p.show_result
      FROM outcomes AS o
     CROSS JOIN opt AS p
      LEFT JOIN writes AS w ON w.id = o.write_id
      LEFT JOIN ends AS n ON n.run_id = o.run_id
      LEFT JOIN acts AS k ON k.write_id = o.write_id
      LEFT JOIN (SELECT DISTINCT ON (lower(regexp_replace(s.file_name, '\.iwp$', '', 'i')))
                        lower(regexp_replace(s.file_name, '\.iwp$', '', 'i')) AS key, s.file_name, s.folder
                   FROM scanned AS s
                  ORDER BY lower(regexp_replace(s.file_name, '\.iwp$', '', 'i')), s.file_at DESC) AS q
             ON o.program IS NULL AND q.key = lower(regexp_replace(coalesce(w.title, ''), '\.iwp$', '', 'i'))
     CROSS JOIN LATERAL (SELECT coalesce(regexp_replace(o.program, '[\\/][^\\/]*$', ''), q.folder, '') AS dir) AS d
     CROSS JOIN LATERAL (
          SELECT coalesce(array_agg(x.value ORDER BY x.position), '{}') AS field_values,
                 coalesce(max(x.value) FILTER (WHERE x.position = 1), '') AS part,
                 coalesce(max(x.value) FILTER (WHERE x.position = 2), '') AS lot,
                 coalesce(max(x.value) FILTER (WHERE x.position = 3), '') AS press,
                 string_agg(x.name, '、' ORDER BY x.position) FILTER (WHERE x.position <= 3 AND x.value = '') AS lack
            FROM (SELECT c.position, c.name, inspec.inspec_value(w.export, c.prompt, c.name, o.run_fields, w.fields) AS value
                    FROM cols AS c) AS x) AS v
),
routes AS (
    -- 歸檔路徑：InSpecTool 跑完自動歸檔照料號、批號、壓合組 {壓合 - 之前}\{料號第一字}\{料號 - 前段}-{後段第一字}\{料號}_{批號}.txt，缺一個就不歸檔；
    -- 歸檔視窗的路徑是操作員最後一次打的或選的檔，沒有就照料號算，算不出資料夾就用量測程式所在的那一層
    SELECT f.*,
           CASE WHEN inspec.inspec_folder(f.part, f.press) <> '' AND inspec.inspec_safe(f.lot) <> ''
                THEN inspec.inspec_folder(f.part, f.press) || E'\\' || inspec.inspec_safe(f.part) || '_' || inspec.inspec_safe(f.lot) || '.txt' ELSE '' END AS relative,
           coalesce(f.typed,
                    CASE WHEN inspec.inspec_safe(f.manual_part) = '' THEN ''
                         ELSE inspec.inspec_join(inspec.inspec_join(f.log_folder, coalesce(nullif(inspec.inspec_folder(f.manual_part, f.press), ''), f.program_folder)),
                                              inspec.inspec_safe(CASE WHEN f.lot <> '' THEN f.manual_part || '_' || f.lot ELSE f.manual_part END) || '.txt') END) AS target
      FROM facts AS f
),
spots AS (
    -- 可以寫的檔，照先後：自動歸檔是系統紀錄資料夾、備份輸出路徑底下同樣的相對路徑；歸檔視窗是路徑、備份輸出路徑底下同樣的相對路徑（不在系統紀錄資料夾底下就只取檔名）；
    -- 空的與有一層超過 255 字的不算。還等著歸檔：資料庫裡的、還沒歸檔也沒按不歸檔，而且是 InSpec 自己寫入，或開跑後 InSpec 不見、平台被關掉才寫入（按了停止的不算）
    SELECT r.*, m.main, m.spare, m.fallback,
           array_remove(ARRAY[CASE WHEN m.main <> '' AND NOT inspec.inspec_overlong(m.main) THEN m.main END,
                              CASE WHEN m.spare <> '' AND NOT inspec.inspec_overlong(m.spare) THEN m.spare END], NULL) AS auto_targets,
           array_remove(ARRAY[CASE WHEN r.target <> '' AND NOT inspec.inspec_overlong(r.target) THEN r.target END,
                              CASE WHEN m.fallback <> '' AND NOT inspec.inspec_overlong(m.fallback) THEN m.fallback END], NULL) AS manual_targets,
           r.kept AND r.write_id IS NOT NULL AND r.archive IS NULL AND NOT r.skipped
               AND (r.run_id IS NULL OR (r.finish_id IS NULL AND NOT r.stopped AND (r.aborted_at IS NOT NULL OR r.lost))) AS pending
      FROM routes AS r
     CROSS JOIN LATERAL (
          SELECT CASE WHEN r.relative <> '' AND r.log_folder <> '' THEN inspec.inspec_join(r.log_folder, r.relative) ELSE '' END AS main,
                 CASE WHEN r.relative <> '' AND r.backup_folder <> '' THEN inspec.inspec_join(r.backup_folder, r.relative) ELSE '' END AS spare,
                 CASE WHEN r.backup_folder <> '' AND r.target <> ''
                      THEN inspec.inspec_join(r.backup_folder,
                               CASE WHEN r.log_folder <> ''
                                         AND left(lower(r.target), length(regexp_replace(r.log_folder, '[\\/]+$', '')) + 1) = lower(regexp_replace(r.log_folder, '[\\/]+$', '') || E'\\')
                                    THEN substr(r.target, length(regexp_replace(r.log_folder, '[\\/]+$', '')) + 2)
                                    ELSE regexp_replace(r.target, '^.*[\\/]', '') END)
                      ELSE '' END AS fallback) AS m
),
unended AS (
    -- 按下執行之後還沒收尾的每一次（只看資料庫裡的）
    SELECT r.id
      FROM ev AS r
      LEFT JOIN ends AS n ON n.run_id = r.id
     WHERE r.type = 'run'
       AND r.kept
       AND NOT coalesce(n.absent, false)
       AND n.finish_id IS NULL
       AND n.stopped_at IS NULL
       AND n.aborted_at IS NULL
       AND NOT coalesce(n.lost, false)
),
live_runs AS (
    -- 現在還沒了結的每一次執行：還沒收尾的，與它的寫入還等著歸檔的
    SELECT u.id FROM unended AS u
    UNION
    SELECT s.run_id FROM spots AS s WHERE s.pending AND s.run_id IS NOT NULL
),
live_writes AS (
    -- 現在還沒了結的每一筆寫入：等著歸檔的，與還沒了結的那幾次執行的每一筆（那一次之後被記成 InSpec 不見、平台被關掉，它就要等著歸檔）
    SELECT s.write_id AS id FROM spots AS s WHERE s.pending
    UNION
    SELECT w.id FROM writes AS w JOIN live_runs AS l ON l.id = w.run_id WHERE w.kept
),
anchors AS (
    -- 資料庫裡還有照標題列 run_{編號} 認到的寫入的那幾次執行：那一筆屬於哪一次、等不等著歸檔，要從那一次與它的收尾算
    SELECT w.run_id AS id FROM writes AS w WHERE w.kept AND w.ref_id IS NULL AND w.run_id IS NOT NULL
),
held AS (
    -- 現在的樣子還要用、封存先不帶走的列（只看資料庫裡的）：上面那幾次執行與每一筆寫入，與指向它們的事（收尾、提示、訊息；歸檔視窗裡改的料號、打的路徑、選的檔、找不到）
    SELECT l.id FROM live_runs AS l
    UNION
    SELECT a.id FROM anchors AS a
    UNION
    SELECT w.id FROM live_writes AS w
    UNION
    SELECT e.id
      FROM ev AS e
     WHERE e.kept
       AND e.type IN ('absent', 'prompt', 'alert', 'finish', 'stop', 'abort', 'lost')
       AND (e.ref_id IN (SELECT l.id FROM live_runs AS l) OR e.ref_id IN (SELECT a.id FROM anchors AS a))
    UNION
    SELECT e.id
      FROM ev AS e
     WHERE e.kept
       AND e.type IN ('part', 'path', 'pick', 'skip', 'archive', 'miss')
       AND e.ref_id IN (SELECT w.id FROM live_writes AS w)
)
-- setting：每一項設定現在的值（每一項最後寫下的那一列）
SELECT ('setting')::character varying(7) AS type,
       (c.id)::integer AS id,
       NULL::integer AS ref_id,
       (0)::numeric AS ord,
       (c.setting_key)::character varying(12) AS setting_key,
       (c.enabled)::boolean AS enabled,
       (c.number)::numeric AS number,
       (c.path)::character varying(32767) AS path,
       (c.value)::text AS value,
       ('已儲存 ' || to_char(c.created_at, 'HH24:MI'))::character varying(16) AS saved_text,
       NULL::character varying(50) AS name,
       NULL::character varying(255) AS prompt,
       NULL::character varying(255) AS prompt_key,
       NULL::character varying(7) AS mode,
       NULL::boolean AS editable,
       NULL::integer AS sort,
       NULL::integer AS position,
       NULL::integer AS up_id,
       NULL::integer AS down_id,
       NULL::integer AS next_sort,
       NULL::character varying(40) AS field_saved,
       NULL::character varying(32767) AS program_name,
       NULL::character varying(32767) AS name_key,
       NULL::boolean AS setup,
       NULL::character varying(16) AS changed_text,
       NULL::character varying(32767) AS folder,
       NULL::timestamp with time zone AS file_at,
       NULL::integer AS write_id,
       NULL::character varying(10) AS day,
       NULL::character varying(16) AS time_text,
       NULL::text[] AS field_values,
       NULL::character varying(16) AS seconds_text,
       NULL::boolean AS archived,
       NULL::boolean AS stopped,
       NULL::character varying(16) AS archive_mark,
       NULL::character varying(9) AS archive_ink,
       NULL::text AS search_key,
       NULL::character varying(4) AS title,
       NULL::character varying(16) AS elapsed_text,
       NULL::character varying(32767) AS archive_text,
       NULL::character varying(19) AS started_text,
       NULL::text AS note,
       NULL::text AS status_text,
       NULL::boolean AS shown,
       NULL::character varying(32767) AS copy_path,
       NULL::text AS export,
       NULL::text[] AS targets,
       NULL::character varying(8) AS written_text,
       NULL::integer AS pending_count,
       NULL::character varying(32767) AS target,
       NULL::text AS part,
       NULL::text AS fault,
       NULL::text AS saved_note,
       NULL::text AS value_text,
       NULL::integer AS run_count,
       NULL::boolean AS aborted
  FROM cfg AS c
UNION ALL
-- field：還在的每一個欄位，照先後
SELECT ('field')::character varying(7) AS type,
       (f.key)::integer AS id,
       NULL::integer AS ref_id,
       (f.position)::numeric AS ord,
       NULL::character varying(12) AS setting_key,
       NULL::boolean AS enabled,
       NULL::numeric AS number,
       NULL::character varying(32767) AS path,
       NULL::text AS value,
       NULL::character varying(16) AS saved_text,
       (f.name)::character varying(50) AS name,
       (f.prompt)::character varying(255) AS prompt,
       (upper(f.prompt))::character varying(255) AS prompt_key,
       (f.mode)::character varying(7) AS mode,
       (f.editable)::boolean AS editable,
       (f.sort)::integer AS sort,
       (f.position)::integer AS position,
       (f.up_id)::integer AS up_id,
       (f.down_id)::integer AS down_id,
       (f.next_sort)::integer AS next_sort,
       ('已儲存 ' || f.total || ' 個欄位 · ' || to_char(z.at, 'HH24:MI'))::character varying(40) AS field_saved,
       NULL::character varying(32767) AS program_name,
       NULL::character varying(32767) AS name_key,
       NULL::boolean AS setup,
       NULL::character varying(16) AS changed_text,
       NULL::character varying(32767) AS folder,
       NULL::timestamp with time zone AS file_at,
       NULL::integer AS write_id,
       NULL::character varying(10) AS day,
       NULL::character varying(16) AS time_text,
       NULL::text[] AS field_values,
       NULL::character varying(16) AS seconds_text,
       NULL::boolean AS archived,
       NULL::boolean AS stopped,
       NULL::character varying(16) AS archive_mark,
       NULL::character varying(9) AS archive_ink,
       NULL::text AS search_key,
       NULL::character varying(4) AS title,
       NULL::character varying(16) AS elapsed_text,
       NULL::character varying(32767) AS archive_text,
       NULL::character varying(19) AS started_text,
       NULL::text AS note,
       NULL::text AS status_text,
       NULL::boolean AS shown,
       NULL::character varying(32767) AS copy_path,
       NULL::text AS export,
       NULL::text[] AS targets,
       NULL::character varying(8) AS written_text,
       NULL::integer AS pending_count,
       NULL::character varying(32767) AS target,
       NULL::text AS part,
       NULL::text AS fault,
       NULL::text AS saved_note,
       NULL::text AS value_text,
       NULL::integer AS run_count,
       NULL::boolean AS aborted
  FROM (SELECT c.*,
               lag(c.key) OVER w AS up_id,
               lead(c.key) OVER w AS down_id,
               max(c.sort) OVER () + 1 AS next_sort,
               count(*) OVER () AS total
          FROM cols AS c
        WINDOW w AS (ORDER BY c.position)) AS f
 CROSS JOIN (SELECT max(e.created_at) AS at FROM inspec.inspec AS e WHERE e.type IN ('field', 'drop')) AS z
UNION ALL
-- program：搜尋資料夾現在的每一支量測程式，新的在上
SELECT ('program')::character varying(7) AS type,
       (p.id)::integer AS id,
       NULL::integer AS ref_id,
       (-extract(epoch FROM p.file_at))::numeric AS ord,
       NULL::character varying(12) AS setting_key,
       NULL::boolean AS enabled,
       NULL::numeric AS number,
       (p.path)::character varying(32767) AS path,
       NULL::text AS value,
       NULL::character varying(16) AS saved_text,
       NULL::character varying(50) AS name,
       NULL::character varying(255) AS prompt,
       NULL::character varying(255) AS prompt_key,
       NULL::character varying(7) AS mode,
       NULL::boolean AS editable,
       NULL::integer AS sort,
       NULL::integer AS position,
       NULL::integer AS up_id,
       NULL::integer AS down_id,
       NULL::integer AS next_sort,
       NULL::character varying(40) AS field_saved,
       (p.file_name)::character varying(32767) AS program_name,
       (upper(p.file_name))::character varying(32767) AS name_key,
       (upper(p.file_name) LIKE '%SETUP%')::boolean AS setup,
       (to_char(p.file_at, 'YYYY-MM-DD HH24:MI'))::character varying(16) AS changed_text,
       (p.folder)::character varying(32767) AS folder,
       (p.file_at)::timestamp with time zone AS file_at,
       NULL::integer AS write_id,
       NULL::character varying(10) AS day,
       NULL::character varying(16) AS time_text,
       NULL::text[] AS field_values,
       NULL::character varying(16) AS seconds_text,
       NULL::boolean AS archived,
       NULL::boolean AS stopped,
       NULL::character varying(16) AS archive_mark,
       NULL::character varying(9) AS archive_ink,
       NULL::text AS search_key,
       NULL::character varying(4) AS title,
       NULL::character varying(16) AS elapsed_text,
       NULL::character varying(32767) AS archive_text,
       NULL::character varying(19) AS started_text,
       NULL::text AS note,
       NULL::text AS status_text,
       NULL::boolean AS shown,
       NULL::character varying(32767) AS copy_path,
       NULL::text AS export,
       NULL::text[] AS targets,
       NULL::character varying(8) AS written_text,
       NULL::integer AS pending_count,
       NULL::character varying(32767) AS target,
       NULL::text AS part,
       NULL::text AS fault,
       NULL::text AS saved_note,
       NULL::text AS value_text,
       NULL::integer AS run_count,
       NULL::boolean AS aborted
  FROM scanned AS p
UNION ALL
-- run：每一次執行與每一筆 InSpec 自己寫入的結果，新的在上
SELECT ('run')::character varying(7) AS type,
       (s.id)::integer AS id,
       (s.run_id)::integer AS ref_id,
       (-extract(epoch FROM s.at))::numeric AS ord,
       NULL::character varying(12) AS setting_key,
       NULL::boolean AS enabled,
       NULL::numeric AS number,
       (s.program)::character varying(32767) AS path,
       NULL::text AS value,
       NULL::character varying(16) AS saved_text,
       NULL::character varying(50) AS name,
       NULL::character varying(255) AS prompt,
       NULL::character varying(255) AS prompt_key,
       NULL::character varying(7) AS mode,
       NULL::boolean AS editable,
       NULL::integer AS sort,
       NULL::integer AS position,
       NULL::integer AS up_id,
       NULL::integer AS down_id,
       NULL::integer AS next_sort,
       NULL::character varying(40) AS field_saved,
       (s.program_name)::character varying(32767) AS program_name,
       NULL::character varying(32767) AS name_key,
       NULL::boolean AS setup,
       NULL::character varying(16) AS changed_text,
       NULL::character varying(32767) AS folder,
       NULL::timestamp with time zone AS file_at,
       (s.write_id)::integer AS write_id,
       (to_char(s.at, 'YYYY-MM-DD'))::character varying(10) AS day,
       (t.time_text)::character varying(16) AS time_text,
       (s.field_values)::text[] AS field_values,
       (t.seconds)::character varying(16) AS seconds_text,
       (s.archive IS NOT NULL)::boolean AS archived,
       (s.stopped)::boolean AS stopped,
       (t.mark)::character varying(16) AS archive_mark,
       (CASE WHEN s.archive IS NULL THEN 'Danger' END)::character varying(9) AS archive_ink,
       (upper(concat_ws(' ', t.time_text, s.program_name, array_to_string(s.field_values, ' '), t.seconds, t.mark)))::text AS search_key,
       (CASE WHEN s.archive IS NOT NULL THEN '已歸檔' ELSE '沒有歸檔' END)::character varying(4) AS title,
       (coalesce(t.seconds || ' 秒', ''))::character varying(16) AS elapsed_text,
       (coalesce(s.archive, '—'))::character varying(32767) AS archive_text,
       (to_char(s.at, 'YYYY-MM-DD HH24:MI:SS'))::character varying(19) AS started_text,
       (t.note)::text AS note,
       (CASE WHEN s.archive IS NOT NULL THEN '已歸檔 ' || regexp_replace(s.archive, '^.*[\\/]', '')
             WHEN NOT s.stopped AND s.aborted_at IS NOT NULL THEN '沒有歸檔 · InSpec 中途被關掉' ELSE t.note END)::text AS status_text,
       (NOT s.stopped AND (s.archive IS NULL OR s.show_result))::boolean AS shown,
       (CASE WHEN s.run_id IS NOT NULL THEN inspec.inspec_join(regexp_replace(s.input_file, '[\\/][^\\/]*$', ''), 'run_' || s.run_id || '.iwp') END)::character varying(32767) AS copy_path,
       (s.export)::text AS export,
       (s.auto_targets)::text[] AS targets,
       NULL::character varying(8) AS written_text,
       ((SELECT count(*) FROM spots AS x WHERE x.pending))::integer AS pending_count,
       NULL::character varying(32767) AS target,
       NULL::text AS part,
       NULL::text AS fault,
       (CASE WHEN s.manual AND s.archive IS NOT NULL AND lower(s.archive) <> lower(s.target)
                  THEN CASE WHEN inspec.inspec_overlong(s.target) THEN s.target || ' 有一層超過 255 字' ELSE '找不到 ' || s.target || ' 所在的磁碟或網路資料夾' END || '，已改存到 ' || s.archive END)::text AS saved_note,
       NULL::text AS value_text,
       NULL::integer AS run_count,
       (NOT s.stopped AND s.aborted_at IS NOT NULL)::boolean AS aborted
  FROM spots AS s
 CROSS JOIN LATERAL (
      SELECT to_char(s.at, 'YYYY-MM-DD HH24:MI') AS time_text,
             to_char(round(extract(epoch FROM (s.ended_at - s.at))::numeric, 1), 'FM999990.0') AS seconds,
             CASE WHEN s.archive IS NOT NULL THEN '已歸檔' WHEN s.stopped THEN '沒有歸檔 · 已停止' ELSE '沒有歸檔' END AS mark,
             CASE WHEN s.stopped THEN '已停止，沒有歸檔。'
                  ELSE nullif(concat_ws(' ',
                      CASE WHEN s.absent THEN '這台電腦找不到 InSpec 的安裝位置，沒有執行。' END,
                      CASE WHEN s.aborted_at IS NOT NULL THEN 'InSpec 中途被關掉' || CASE WHEN s.write_id IS NULL THEN '，這一次沒有寫入結果' ELSE '' END END,
                      CASE WHEN s.lost THEN '開跑之後平台被關掉，這一次沒有收尾。' END,
                      CASE WHEN s.finish_id IS NOT NULL AND s.write_id IS NULL THEN 'InSpec 跑完了，但匯出是空的（程式裡沒有設定要匯出的項目），沒有歸檔。' END,
                      CASE WHEN s.finish_id IS NOT NULL AND s.write_id IS NOT NULL AND s.archive IS NULL AND s.relative = ''
                           THEN coalesce('沒有' || s.lack || '，沒有歸檔。', '組不出歸檔路徑，沒有歸檔。') END,
                      CASE WHEN NOT s.manual AND s.archive IS NOT NULL AND s.archive = s.spare AND s.main <> '' AND s.main <> s.spare THEN '主要路徑找不到，改寫到備份路徑。' END,
                      CASE WHEN s.miss_id IS NOT NULL AND s.archive IS NULL THEN '系統紀錄資料夾與備份輸出路徑都找不到，沒有歸檔。' END,
                      CASE WHEN s.finish_id IS NOT NULL AND s.archive IS NULL AND s.miss_id IS NULL AND inspec.inspec_overlong(s.main) THEN '路徑裡有一層超過 Windows 的 255 字上限，沒有歸檔：' || s.main END,
                      CASE WHEN s.alerts IS NOT NULL THEN 'InSpec 訊息：' || s.alerts END), '') END AS note) AS t
UNION ALL
-- pending：等著在歸檔視窗歸檔的每一筆，先寫入的在前
SELECT ('pending')::character varying(7) AS type,
       (s.write_id)::integer AS id,
       (s.run_id)::integer AS ref_id,
       (s.write_id)::numeric AS ord,
       NULL::character varying(12) AS setting_key,
       NULL::boolean AS enabled,
       NULL::numeric AS number,
       NULL::character varying(32767) AS path,
       NULL::text AS value,
       NULL::character varying(16) AS saved_text,
       NULL::character varying(50) AS name,
       NULL::character varying(255) AS prompt,
       NULL::character varying(255) AS prompt_key,
       NULL::character varying(7) AS mode,
       NULL::boolean AS editable,
       NULL::integer AS sort,
       NULL::integer AS position,
       NULL::integer AS up_id,
       NULL::integer AS down_id,
       NULL::integer AS next_sort,
       NULL::character varying(40) AS field_saved,
       (s.program_name)::character varying(32767) AS program_name,
       NULL::character varying(32767) AS name_key,
       NULL::boolean AS setup,
       NULL::character varying(16) AS changed_text,
       NULL::character varying(32767) AS folder,
       NULL::timestamp with time zone AS file_at,
       NULL::integer AS write_id,
       NULL::character varying(10) AS day,
       NULL::character varying(16) AS time_text,
       NULL::text[] AS field_values,
       NULL::character varying(16) AS seconds_text,
       NULL::boolean AS archived,
       NULL::boolean AS stopped,
       NULL::character varying(16) AS archive_mark,
       NULL::character varying(9) AS archive_ink,
       NULL::text AS search_key,
       NULL::character varying(4) AS title,
       NULL::character varying(16) AS elapsed_text,
       NULL::character varying(32767) AS archive_text,
       NULL::character varying(19) AS started_text,
       NULL::text AS note,
       NULL::text AS status_text,
       NULL::boolean AS shown,
       NULL::character varying(32767) AS copy_path,
       (s.export)::text AS export,
       (s.manual_targets)::text[] AS targets,
       (to_char(s.written_at, 'HH24:MI:SS'))::character varying(8) AS written_text,
       (s.total)::integer AS pending_count,
       (s.target)::character varying(32767) AS target,
       (s.manual_part)::text AS part,
       (CASE WHEN s.target = '' THEN '路徑是空的：填上料號，或在路徑直接打要存的檔。'
                  WHEN cardinality(s.manual_targets) = 0 THEN '路徑裡有一層超過 Windows 的 255 字上限，沒有歸檔。'
                  WHEN s.miss_id > coalesce(s.edit_id, 0) THEN '找不到 ' || array_to_string(ARRAY[nullif(s.target, ''), nullif(s.fallback, '')], '、') || ' 所在的磁碟或網路資料夾，沒有歸檔。' END)::text AS fault,
       NULL::text AS saved_note,
       NULL::text AS value_text,
       NULL::integer AS run_count,
       NULL::boolean AS aborted
  FROM (SELECT x.*, count(*) OVER () AS total FROM spots AS x WHERE x.pending) AS s
UNION ALL
-- open：按下執行之後還沒收尾的每一次（只看資料庫裡的）
SELECT ('open')::character varying(7) AS type,
       (r.id)::integer AS id,
       (r.id)::integer AS ref_id,
       (r.id)::numeric AS ord,
       NULL::character varying(12) AS setting_key,
       NULL::boolean AS enabled,
       NULL::numeric AS number,
       NULL::character varying(32767) AS path,
       NULL::text AS value,
       NULL::character varying(16) AS saved_text,
       NULL::character varying(50) AS name,
       NULL::character varying(255) AS prompt,
       NULL::character varying(255) AS prompt_key,
       NULL::character varying(7) AS mode,
       NULL::boolean AS editable,
       NULL::integer AS sort,
       NULL::integer AS position,
       NULL::integer AS up_id,
       NULL::integer AS down_id,
       NULL::integer AS next_sort,
       NULL::character varying(40) AS field_saved,
       NULL::character varying(32767) AS program_name,
       NULL::character varying(32767) AS name_key,
       NULL::boolean AS setup,
       NULL::character varying(16) AS changed_text,
       NULL::character varying(32767) AS folder,
       NULL::timestamp with time zone AS file_at,
       NULL::integer AS write_id,
       NULL::character varying(10) AS day,
       NULL::character varying(16) AS time_text,
       NULL::text[] AS field_values,
       NULL::character varying(16) AS seconds_text,
       NULL::boolean AS archived,
       NULL::boolean AS stopped,
       NULL::character varying(16) AS archive_mark,
       NULL::character varying(9) AS archive_ink,
       NULL::text AS search_key,
       NULL::character varying(4) AS title,
       NULL::character varying(16) AS elapsed_text,
       NULL::character varying(32767) AS archive_text,
       NULL::character varying(19) AS started_text,
       NULL::text AS note,
       NULL::text AS status_text,
       NULL::boolean AS shown,
       NULL::character varying(32767) AS copy_path,
       NULL::text AS export,
       NULL::text[] AS targets,
       NULL::character varying(8) AS written_text,
       NULL::integer AS pending_count,
       NULL::character varying(32767) AS target,
       NULL::text AS part,
       NULL::text AS fault,
       NULL::text AS saved_note,
       NULL::text AS value_text,
       NULL::integer AS run_count,
       NULL::boolean AS aborted
  FROM unended AS r
UNION ALL
-- prompt：每一次執行 InSpec 問的每一個提示，照問的先後；name 是提示相同的那一個欄位
SELECT ('prompt')::character varying(7) AS type,
       (p.id)::integer AS id,
       (p.ref_id)::integer AS ref_id,
       (p.id)::numeric AS ord,
       NULL::character varying(12) AS setting_key,
       NULL::boolean AS enabled,
       NULL::numeric AS number,
       NULL::character varying(32767) AS path,
       NULL::text AS value,
       NULL::character varying(16) AS saved_text,
       (coalesce(c.name, p.prompt))::character varying(50) AS name,
       (p.prompt)::character varying(255) AS prompt,
       NULL::character varying(255) AS prompt_key,
       NULL::character varying(7) AS mode,
       NULL::boolean AS editable,
       NULL::integer AS sort,
       NULL::integer AS position,
       NULL::integer AS up_id,
       NULL::integer AS down_id,
       NULL::integer AS next_sort,
       NULL::character varying(40) AS field_saved,
       NULL::character varying(32767) AS program_name,
       NULL::character varying(32767) AS name_key,
       NULL::boolean AS setup,
       NULL::character varying(16) AS changed_text,
       NULL::character varying(32767) AS folder,
       NULL::timestamp with time zone AS file_at,
       NULL::integer AS write_id,
       NULL::character varying(10) AS day,
       NULL::character varying(16) AS time_text,
       NULL::text[] AS field_values,
       NULL::character varying(16) AS seconds_text,
       NULL::boolean AS archived,
       NULL::boolean AS stopped,
       NULL::character varying(16) AS archive_mark,
       NULL::character varying(9) AS archive_ink,
       NULL::text AS search_key,
       NULL::character varying(4) AS title,
       NULL::character varying(16) AS elapsed_text,
       NULL::character varying(32767) AS archive_text,
       NULL::character varying(19) AS started_text,
       NULL::text AS note,
       NULL::text AS status_text,
       NULL::boolean AS shown,
       NULL::character varying(32767) AS copy_path,
       NULL::text AS export,
       NULL::text[] AS targets,
       NULL::character varying(8) AS written_text,
       NULL::integer AS pending_count,
       NULL::character varying(32767) AS target,
       NULL::text AS part,
       NULL::text AS fault,
       NULL::text AS saved_note,
       (coalesce(nullif(p.value, ''), '—'))::text AS value_text,
       NULL::integer AS run_count,
       NULL::boolean AS aborted
  FROM ev AS p
  LEFT JOIN LATERAL (SELECT c.name FROM cols AS c WHERE upper(c.prompt) = upper(p.prompt) ORDER BY c.position LIMIT 1) AS c ON true
 WHERE p.type = 'prompt'
UNION ALL
-- total：一共有幾次執行與 InSpec 自己寫入（最近執行一筆都沒有時寫哪一句）
SELECT ('total')::character varying(7) AS type,
       (0)::integer AS id,
       NULL::integer AS ref_id,
       (0)::numeric AS ord,
       NULL::character varying(12) AS setting_key,
       NULL::boolean AS enabled,
       NULL::numeric AS number,
       NULL::character varying(32767) AS path,
       NULL::text AS value,
       NULL::character varying(16) AS saved_text,
       NULL::character varying(50) AS name,
       NULL::character varying(255) AS prompt,
       NULL::character varying(255) AS prompt_key,
       NULL::character varying(7) AS mode,
       NULL::boolean AS editable,
       NULL::integer AS sort,
       NULL::integer AS position,
       NULL::integer AS up_id,
       NULL::integer AS down_id,
       NULL::integer AS next_sort,
       NULL::character varying(40) AS field_saved,
       NULL::character varying(32767) AS program_name,
       NULL::character varying(32767) AS name_key,
       NULL::boolean AS setup,
       NULL::character varying(16) AS changed_text,
       NULL::character varying(32767) AS folder,
       NULL::timestamp with time zone AS file_at,
       NULL::integer AS write_id,
       NULL::character varying(10) AS day,
       NULL::character varying(16) AS time_text,
       NULL::text[] AS field_values,
       NULL::character varying(16) AS seconds_text,
       NULL::boolean AS archived,
       NULL::boolean AS stopped,
       NULL::character varying(16) AS archive_mark,
       NULL::character varying(9) AS archive_ink,
       NULL::text AS search_key,
       NULL::character varying(4) AS title,
       NULL::character varying(16) AS elapsed_text,
       NULL::character varying(32767) AS archive_text,
       NULL::character varying(19) AS started_text,
       NULL::text AS note,
       NULL::text AS status_text,
       NULL::boolean AS shown,
       NULL::character varying(32767) AS copy_path,
       NULL::text AS export,
       NULL::text[] AS targets,
       NULL::character varying(8) AS written_text,
       NULL::integer AS pending_count,
       NULL::character varying(32767) AS target,
       NULL::text AS part,
       NULL::text AS fault,
       NULL::text AS saved_note,
       NULL::text AS value_text,
       (t.n)::integer AS run_count,
       NULL::boolean AS aborted
  FROM (SELECT count(*) AS n FROM outcomes) AS t
UNION ALL
-- keep：現在的樣子還要用、封存先不帶走的每一列（inspec 的流水號）；平台的封存照 inspec.inspec_archive_rows() 讀它
SELECT ('keep')::character varying(7) AS type,
       (h.id)::integer AS id,
       NULL::integer AS ref_id,
       (h.id)::numeric AS ord,
       NULL::character varying(12) AS setting_key,
       NULL::boolean AS enabled,
       NULL::numeric AS number,
       NULL::character varying(32767) AS path,
       NULL::text AS value,
       NULL::character varying(16) AS saved_text,
       NULL::character varying(50) AS name,
       NULL::character varying(255) AS prompt,
       NULL::character varying(255) AS prompt_key,
       NULL::character varying(7) AS mode,
       NULL::boolean AS editable,
       NULL::integer AS sort,
       NULL::integer AS position,
       NULL::integer AS up_id,
       NULL::integer AS down_id,
       NULL::integer AS next_sort,
       NULL::character varying(40) AS field_saved,
       NULL::character varying(32767) AS program_name,
       NULL::character varying(32767) AS name_key,
       NULL::boolean AS setup,
       NULL::character varying(16) AS changed_text,
       NULL::character varying(32767) AS folder,
       NULL::timestamp with time zone AS file_at,
       NULL::integer AS write_id,
       NULL::character varying(10) AS day,
       NULL::character varying(16) AS time_text,
       NULL::text[] AS field_values,
       NULL::character varying(16) AS seconds_text,
       NULL::boolean AS archived,
       NULL::boolean AS stopped,
       NULL::character varying(16) AS archive_mark,
       NULL::character varying(9) AS archive_ink,
       NULL::text AS search_key,
       NULL::character varying(4) AS title,
       NULL::character varying(16) AS elapsed_text,
       NULL::character varying(32767) AS archive_text,
       NULL::character varying(19) AS started_text,
       NULL::text AS note,
       NULL::text AS status_text,
       NULL::boolean AS shown,
       NULL::character varying(32767) AS copy_path,
       NULL::text AS export,
       NULL::text[] AS targets,
       NULL::character varying(8) AS written_text,
       NULL::integer AS pending_count,
       NULL::character varying(32767) AS target,
       NULL::text AS part,
       NULL::text AS fault,
       NULL::text AS saved_note,
       NULL::text AS value_text,
       NULL::integer AS run_count,
       NULL::boolean AS aborted
  FROM held AS h
 ORDER BY type, ord, id;

COMMENT ON VIEW inspec.vw_inspec IS 'InSpecTool：從 inspec 記下的每一件事算出現在的樣子（紀錄接上這一次查詢交進來的封存列）。setting 每一項設定現在的值；field 還在的每一個欄位，照順序；program 搜尋資料夾現在的每一支量測程式，新的在上；run 每一次執行與每一筆 InSpec 自己寫入的結果，新的在上；pending 等著在歸檔視窗歸檔的每一筆，先寫入的在前；open 按下執行之後還沒收尾的每一次；prompt 每一次執行 InSpec 問的每一個提示，照問的先後；total 一共有幾次；keep 現在的樣子還要用、封存先不帶走的每一列（只看資料庫裡的）';

COMMENT ON COLUMN inspec.vw_inspec.type IS 'setting、field、program、run、pending、open、prompt、total、keep（見 view 的說明）';

COMMENT ON COLUMN inspec.vw_inspec.id IS '[setting][program][prompt] inspec 那一列的流水號；[field] 這個欄位的編號（它第一次寫下的那一列）；[run][open] 按下執行那一列，InSpec 自己寫入是寫入那一列；[pending] 寫入那一列；[total] 0；[keep] 先留在資料庫的那一列';

COMMENT ON COLUMN inspec.vw_inspec.ref_id IS '[run][pending][open] 哪一次執行，InSpec 自己寫入是空的；[prompt] 哪一次執行';

COMMENT ON COLUMN inspec.vw_inspec.ord IS '同一種列裡的先後：[field] 第幾欄；[program][run] 新的在前；[pending][open][prompt][keep] 先發生的在前';

COMMENT ON COLUMN inspec.vw_inspec.setting_key IS '[setting] 哪一項（見 inspec.setting_key）';

COMMENT ON COLUMN inspec.vw_inspec.enabled IS '[setting] 開關類的值（showResult）';

COMMENT ON COLUMN inspec.vw_inspec.number IS '[setting] 數字類的值：interval 條碼解析間隔（毫秒）、leftWidth 量測頁左欄寬 px';

COMMENT ON COLUMN inspec.vw_inspec.path IS '[setting] 路徑類的值，清掉是空的；[program] 量測程式完整路徑；[run] 執行的 .iwp 原檔，InSpec 自己寫入是空的';

COMMENT ON COLUMN inspec.vw_inspec.value IS '[setting] 文字類的值：recentLayout 最近執行那張表的版面';

COMMENT ON COLUMN inspec.vw_inspec.saved_text IS '[setting] 已儲存 HH24:MI（最後一次改這一項的時刻）';

COMMENT ON COLUMN inspec.vw_inspec.name IS '[field] 欄位名稱；[prompt] 提示相同（不分大小寫）的那一個欄位的名稱，沒有就是提示文字';

COMMENT ON COLUMN inspec.vw_inspec.prompt IS '[field] 對應的 InSpec 提示文字；[prompt] InSpec 問的提示文字';

COMMENT ON COLUMN inspec.vw_inspec.prompt_key IS '[field] 提示文字轉大寫，跟 InSpec 問的比對（不分大小寫）';

COMMENT ON COLUMN inspec.vw_inspec.mode IS '[field] fill＝直接填；confirm＝先確認再填';

COMMENT ON COLUMN inspec.vw_inspec.editable IS '[field] 量測頁上可否改';

COMMENT ON COLUMN inspec.vw_inspec.sort IS '[field] 存著的先後；上移下移就是跟旁邊那一欄換這個值';

COMMENT ON COLUMN inspec.vw_inspec.position IS '[field] 第幾欄，從 1 起算，也是條碼的第幾段；第 1 欄是料號（找量測程式、整理大小寫），第 1～3 欄是料號、批號、壓合（組歸檔路徑）';

COMMENT ON COLUMN inspec.vw_inspec.up_id IS '[field] 上面那一欄的編號；第一欄是空的';

COMMENT ON COLUMN inspec.vw_inspec.down_id IS '[field] 下面那一欄的編號；最後一欄是空的';

COMMENT ON COLUMN inspec.vw_inspec.next_sort IS '[field] 新增的欄位排在最後要存的先後';

COMMENT ON COLUMN inspec.vw_inspec.field_saved IS '[field] 已儲存 N 個欄位 · HH24:MI（最後一次改欄位結構的時刻）';

COMMENT ON COLUMN inspec.vw_inspec.program_name IS '[program] 量測程式的檔名；[run][pending] 這一次的量測程式檔名（InSpec 自己寫入是標題列上的名稱，搜尋資料夾找得到就是它的檔名），不知道是空的';

COMMENT ON COLUMN inspec.vw_inspec.name_key IS '[program] 檔名轉大寫，跟料號比對';

COMMENT ON COLUMN inspec.vw_inspec.setup IS '[program] 檔名含 SETUP（不分大小寫）';

COMMENT ON COLUMN inspec.vw_inspec.changed_text IS '[program] 修改時刻 YYYY-MM-DD HH24:MI';

COMMENT ON COLUMN inspec.vw_inspec.folder IS '[program] 量測程式所在的資料夾（完整路徑），寫在檔名下面';

COMMENT ON COLUMN inspec.vw_inspec.file_at IS '[program] 修改時刻；inspec.inspec_scan 照路徑與它認哪幾支是新的或改過的';

COMMENT ON COLUMN inspec.vw_inspec.write_id IS '[run] InSpec 寫出的那一筆（歸檔視窗的每一件事指向它）；InSpec 沒寫出東西是空的';

COMMENT ON COLUMN inspec.vw_inspec.day IS '[run] 按下執行（InSpec 自己寫入是寫入）的那一天 YYYY-MM-DD；最近執行照它看某一段日子';

COMMENT ON COLUMN inspec.vw_inspec.time_text IS '[run] 按下執行（InSpec 自己寫入是寫入）的時刻 YYYY-MM-DD HH24:MI';

COMMENT ON COLUMN inspec.vw_inspec.field_values IS '[run] 每一個欄位這一次的值，照現在的欄位順序；沒有值是空字串';

COMMENT ON COLUMN inspec.vw_inspec.seconds_text IS '[run] 從按下執行到跑完（或按了停止、InSpec 不見）幾秒，一位小數；沒有收尾、InSpec 自己寫入是空的';

COMMENT ON COLUMN inspec.vw_inspec.archived IS '[run] 歸檔了';

COMMENT ON COLUMN inspec.vw_inspec.stopped IS '[run] 按了停止';

COMMENT ON COLUMN inspec.vw_inspec.archive_mark IS '[run] 最近執行的歸檔那一格：已歸檔、沒有歸檔；按了停止是「沒有歸檔 · 已停止」';

COMMENT ON COLUMN inspec.vw_inspec.archive_ink IS '[run] 歸檔那一格的字色：沒有歸檔是平台的 Danger，歸檔了是空的（跟著那一列）';

COMMENT ON COLUMN inspec.vw_inspec.search_key IS '[run] 最近執行每一欄的字（時間、量測程式、每一個欄位的值、秒、歸檔）接起來轉大寫，最近執行以它搜尋';

COMMENT ON COLUMN inspec.vw_inspec.title IS '[run] 跑完的結果的標題：已歸檔／沒有歸檔';

COMMENT ON COLUMN inspec.vw_inspec.elapsed_text IS '[run] 跑完的結果標題旁的秒數「9.6 秒」；沒有收尾是空字串';

COMMENT ON COLUMN inspec.vw_inspec.archive_text IS '[run] 寫進去的歸檔檔；沒歸檔是破折號';

COMMENT ON COLUMN inspec.vw_inspec.started_text IS '[run] 按下執行的時刻 YYYY-MM-DD HH24:MI:SS';

COMMENT ON COLUMN inspec.vw_inspec.note IS '[run] 備註，也是 InSpec 中途被關掉時跑完的結果的原因：沒執行、沒歸檔（按了停止、InSpec 中途被關掉、缺料號批號壓合的哪幾項、找不到路徑…）、改寫備份路徑的原因與 InSpec 跳出的訊息；沒有是空的';

COMMENT ON COLUMN inspec.vw_inspec.status_text IS '[run] 跑完後量測程式標題旁那一行：已歸檔 {檔名}；InSpec 中途被關掉是「沒有歸檔 · InSpec 中途被關掉」；其他沒有歸檔是備註';

COMMENT ON COLUMN inspec.vw_inspec.shown IS '[run] 跑完要蓋上結果：按了停止不蓋；沒歸檔一定蓋，歸檔了照「跑完顯示結果」';

COMMENT ON COLUMN inspec.vw_inspec.copy_path IS '[run] 這一次執行的副本 run_{編號}.iwp，放在 InSpec 寫入的檔旁邊；InSpec 自己寫入是空的';

COMMENT ON COLUMN inspec.vw_inspec.export IS '[run][pending] InSpec 寫出的這一筆內容；沒寫出東西是空的';

COMMENT ON COLUMN inspec.vw_inspec.targets IS '[run] InSpecTool 跑完自動歸檔可以寫的檔；[pending] 歸檔視窗可以寫的檔；照先後是主要的、備份輸出路徑底下同樣的相對路徑，空的與有一層超過上限的不在裡面';

COMMENT ON COLUMN inspec.vw_inspec.written_text IS '[pending] InSpec 寫入的時刻 HH24:MI:SS（歸檔視窗標題下那一行）';

COMMENT ON COLUMN inspec.vw_inspec.pending_count IS '[run][pending] 現在一共有幾筆等著歸檔（[run] 歸檔視窗歸檔了最後一筆、留著讓人看改存到備份時，標題下那一行照它寫）';

COMMENT ON COLUMN inspec.vw_inspec.target IS '[pending] 歸檔視窗的路徑：操作員打的或選的檔，沒有就照料號算；料號是空的就是空字串';

COMMENT ON COLUMN inspec.vw_inspec.part IS '[pending] 歸檔視窗的料號：操作員最後一次改的或選檔帶出的，沒有就是這一筆的料號';

COMMENT ON COLUMN inspec.vw_inspec.fault IS '[pending] 歸檔視窗寫不成的原因（路徑是空的、有一層超過上限、上一次找不到磁碟而且之後沒改過）；沒有是空的';

COMMENT ON COLUMN inspec.vw_inspec.saved_note IS '[run] 在歸檔視窗歸檔、路徑寫不進去改存到備份的：原因與存到哪裡；不是是空的';

COMMENT ON COLUMN inspec.vw_inspec.value_text IS '[prompt] 填進 InSpec 的值；沒填是破折號';

COMMENT ON COLUMN inspec.vw_inspec.run_count IS '[total] 一共有幾次執行與 InSpec 自己寫入（含這一次交進來的封存列）';

COMMENT ON COLUMN inspec.vw_inspec.aborted IS '[run] InSpec 中途被關掉（跑完之前就不見，不是按了停止）：跑完的結果只寫原因與時間';

-- 程式帳號（helix_app）讀這一支
GRANT SELECT ON inspec.vw_inspec TO helix_app;
