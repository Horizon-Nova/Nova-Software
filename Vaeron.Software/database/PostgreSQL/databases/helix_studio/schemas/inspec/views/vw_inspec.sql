-- InSpecTool：從 inspec 記下的每一件事，照畫面上的值算出量測頁、歸檔視窗與設定要的每一列；同一主題的不同東西用 type 區分
-- state 一列：設定現在的值、條碼框與擋下、找量測程式的字與清單是空的為什麼、清單選中第幾支、一共幾次、等著歸檔的第一筆、執行開不開得了與執行副本的內容、每一格的值、設定搜到幾項、欄位結構存過的那一句
-- setting 每一項設定；field 還在的每一個欄位（照順序，帶這一次的值與最近執行裡它那一欄）；row 設定頁上的每一列現在能不能上下移；program 符合料號的量測程式（新的在上）；
-- recent 最近執行看的那幾天裡搜得到的每一次（新的在上）；run 照編號看的那一次執行或 InSpec 自己寫入；result 那一次跑完要蓋上的結果；prompt 那一次 InSpec 問的每一個提示（照問的先後）；
-- pending 歸檔視窗的那一筆；open 按下執行之後還沒收尾的每一次；match InSpec 問的提示對到的欄位；block InSpec 寫入的一筆；find 設定搜尋之後每一項、每一群看不看得到；
-- deed 要記進 inspec 的一件事（程式照它整列寫進去）；keep 現在的樣子還要用、封存先不帶走的每一列（沒交畫面上的值時才列，平台的封存照 inspec.inspec_archive_rows() 讀它）
-- 畫面上的值資料庫看不到：Store 查之前在同一個交易裡用 set_config('inspec.ask', JSON, true) 交進來，每一個鍵寫在 q
-- 紀錄接上已封存的月份：這一次查詢交進來的封存列（archive.archived('inspec')）跟資料庫裡的一起算；設定、欄位、量測程式不封存，只讀資料庫
-- 每一種列要的值先在 out 寫成一個 JSON，最後照欄名攤成一欄一欄；先後照 ord（同一種列裡），一樣的照 id
CREATE VIEW inspec.vw_inspec AS
WITH ask AS (
    SELECT coalesce(nullif(current_setting('inspec.ask', true), '')::jsonb, '{}'::jsonb) AS a
),
q AS (
    -- 交進來的每一個值；沒交的用預設
    SELECT k.a = '{}'::jsonb AS bare,                                            -- 什麼都沒交：封存讀 keep 列
           coalesce((k.a ->> 'id')::integer, 0) AS id,                            -- 照編號看的那一次執行或寫入（run、result、prompt）；found 指向的那一次 scan
           coalesce((k.a ->> 'item')::integer, 0) AS item,                        -- 歸檔視窗那一筆；0 是等著歸檔的第一筆
           coalesce((k.a ->> 'shown')::integer, 0) AS shown,                      -- 歸檔視窗上現在那一筆
           coalesce(k.a -> 'values', '[]'::jsonb) AS vals,                        -- 左邊每一格，照順序 [{id, name, value}]
           coalesce(k.a ->> 'mode', '') AS mode,                                  -- barcode 照條碼填欄位；fields 條碼跟著欄位；空字串都照畫面
           coalesce(k.a ->> 'barcode', '') AS barcode,                            -- 條碼框的字
           coalesce((k.a ->> 'blocked')::boolean, false) AS blocked,              -- 畫面上現在擋著
           coalesce((k.a ->> 'selected')::integer, 0) AS selected,                -- 清單上選中的那一支
           coalesce((k.a ->> 'recent')::boolean, false) AS recent,                -- 要最近執行
           upper(inspec.inspec_trim(k.a ->> 'keyword')) AS word,                  -- 最近執行的搜尋字
           k.a ->> 'from' AS from_day,                                            -- 最近執行從哪一天 YYYY-MM-DD；null 不限
           k.a ->> 'to' AS to_day,                                                -- 最近執行到哪一天；null 不限
           k.a ->> 'prompt' AS prompt,                                            -- InSpec 問的提示文字
           k.a ->> 'program' AS program,                                          -- 要執行的量測程式檔名
           k.a ->> 'text' AS program_text,                                        -- 那一支量測程式原檔的內容
           k.a ->> 'input' AS input,                                              -- InSpec 寫入的檔現在的內容
           coalesce(k.a ->> 'window', '') AS win,                                 -- InSpec 的標題列
           coalesce(k.a -> 'files', '[]'::jsonb) AS files,                        -- 掃到的每一支 [{Path, Size, At}]
           k.a ->> 'draft' AS draft,                                              -- 歸檔視窗還沒按下歸檔的：part 改了料號、pick 選了檔
           k.a ->> 'save' AS save,                                                -- 要列哪一種 deed：setting、row、flush、move、drop、export、scan、found
           k.a -> 'setting' AS setting,                                           -- 改的那一項設定 {setting_key, enabled, number, path}
           coalesce(k.a -> 'settings', '{}'::jsonb) AS settings,                  -- 設定頁上每一項現在的值 {設定代碼: {path, number}}
           coalesce(k.a -> 'rows', '[]'::jsonb) AS typed_rows,                    -- 設定頁上的每一列 [{id, name, prompt, mode, editable}]
           coalesce((k.a ->> 'move')::integer, 0) AS move,                        -- 上移或下移的那一欄
           coalesce((k.a ->> 'up')::boolean, false) AS up,                        -- 上移；false 是下移
           coalesce((k.a ->> 'drop')::integer, 0) AS dropped,                     -- 移除的那一欄
           k.a ->> 'query' AS query,                                              -- 平台設定的搜尋字
           coalesce(k.a -> 'words', '{}'::jsonb) AS words,                        -- 設定頁上每一項、每一群寫死的字 {代碼: 字}
           coalesce(k.a ->> 'how', '') AS how,                                    -- 歸檔視窗的路徑怎麼來的：auto、typed、picked
           coalesce(k.a ->> 'target', '') AS target,                              -- 歸檔視窗的路徑框（選檔時是選的檔）
           coalesce(k.a ->> 'part', '') AS part                                   -- 歸檔視窗的料號框
      FROM ask AS k
),
ev AS (
    -- 每一件事：資料庫裡的（kept），接上這一次查詢交進來的封存列，與歸檔視窗還沒按下歸檔的那一件（當成最後發生的）
    SELECT i.*, true AS kept FROM inspec.inspec AS i
    UNION ALL
    SELECT a.*, false FROM jsonb_populate_recordset(NULL::inspec.inspec, archive.archived('inspec')) AS a
     WHERE NOT EXISTS (SELECT 1 FROM inspec.inspec AS t WHERE t.id = a.id)  -- 還在表裡的不接第二次
    UNION ALL
    SELECT d.*, false
      FROM q
     CROSS JOIN LATERAL jsonb_populate_record(NULL::inspec.inspec,
                jsonb_build_object('id', 2147483647, 'type', q.draft, 'ref_id', q.item,
                                   'value', CASE WHEN q.draft = 'part' THEN inspec.inspec_trim(q.part) END,
                                   'path', CASE WHEN q.draft = 'pick' THEN q.target END)) AS d
     WHERE q.draft IN ('part', 'pick')
),
cfg AS (
    -- 每一項設定最後寫下的那一列
    SELECT DISTINCT ON (s.setting_key) s.id, s.setting_key, s.enabled, s.number, s.path, s.value, s.created_at
      FROM inspec.inspec AS s
     WHERE s.type = 'setting'
     ORDER BY s.setting_key, s.id DESC
),
opt AS (
    -- 量測頁、算路徑、要不要蓋上結果用到的那幾項設定；條碼解析間隔預設 80 毫秒、左欄預設 380px
    SELECT coalesce(max(c.path) FILTER (WHERE c.setting_key = 'searchFolder'), '') AS search_folder,
           coalesce(max(c.path) FILTER (WHERE c.setting_key = 'logFolder'), '') AS log_folder,
           coalesce(max(c.path) FILTER (WHERE c.setting_key = 'backupFolder'), '') AS backup_folder,
           coalesce(max(c.path) FILTER (WHERE c.setting_key = 'inputFile'), '') AS input_file,
           coalesce(bool_or(c.enabled) FILTER (WHERE c.setting_key = 'showResult'), false) AS show_result,
           coalesce(max(c.number) FILTER (WHERE c.setting_key = 'interval'), 80) AS interval,
           coalesce(max(c.number) FILTER (WHERE c.setting_key = 'leftWidth'), 380) AS left_width,
           coalesce(max(c.value) FILTER (WHERE c.setting_key = 'recentLayout'), '') AS recent_layout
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
colx AS (
    -- 每一個欄位上面、下面那一欄（第一欄沒有上面，最後一欄沒有下面）
    SELECT c.*, lag(c.key) OVER w AS up_id, lead(c.key) OVER w AS down_id
      FROM cols AS c
    WINDOW w AS (ORDER BY c.position)
),
nxt AS (
    -- 新增的欄位排在最後要存的先後；一個欄位都沒有是 1
    SELECT coalesce(max(c.sort) + 1, 1) AS next_sort FROM cols AS c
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
    -- 每一筆寫入之後的事：寫進哪一個歸檔檔、按了不歸檔、都寫不進去、最後一次落地時寫不進去的檔系統回報的原文、操作員最後一次改的料號（選檔就是檔名 {料號}_{批號}.txt 的料號）、打的或選的路徑
    SELECT e.ref_id AS write_id,
           (array_agg(e.path ORDER BY e.id DESC) FILTER (WHERE e.type = 'archive'))[1] AS archive,
           (array_agg(e.message ORDER BY e.id DESC) FILTER (WHERE e.type IN ('archive', 'miss')))[1] AS refused,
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
           k.archive, k.refused, coalesce(k.skipped, false) AS skipped, k.miss_id, k.edit_id, coalesce(k.manual, false) AS manual, k.typed,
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
waiting AS (
    -- 現在一共有幾筆等著歸檔，與先寫入的那一筆
    SELECT count(*)::integer AS total, min(s.write_id) AS first_id FROM spots AS s WHERE s.pending
),
told AS (
    -- 每一個結果寫在畫面上的字：時刻、秒數、歸檔那一格、備註、量測程式上方那一行、改存到備份的原因，與最近執行照它篩的那一天、搜尋比對的字
    SELECT s.*, t.time_text, t.seconds, t.mark, t.note,
           to_char(s.at, 'YYYY-MM-DD') AS day,
           upper(concat_ws(' ', t.time_text, s.program_name, array_to_string(s.field_values, ' '), t.seconds, t.mark)) AS search_key,
           CASE WHEN s.archive IS NOT NULL THEN '已歸檔 ' || regexp_replace(s.archive, '^.*[\\/]', '')
                WHEN NOT s.stopped AND s.aborted_at IS NOT NULL THEN '沒有歸檔 · InSpec 中途被關掉' ELSE t.note END AS status_text,
           CASE WHEN s.manual AND s.archive IS NOT NULL AND lower(s.archive) <> lower(s.target)
                THEN CASE WHEN inspec.inspec_overlong(s.target) THEN s.target || ' 有一層超過 255 字' ELSE '找不到 ' || s.target || ' 所在的磁碟或網路資料夾' END || '，已改存到 ' || s.archive END AS saved_note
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
                          CASE WHEN NOT s.manual AND s.archive IS NOT NULL AND s.archive = s.spare AND s.main <> '' AND s.main <> s.spare THEN '系統紀錄資料夾寫不進去，改寫到備份輸出路徑。' END,
                          CASE WHEN s.miss_id IS NOT NULL AND s.archive IS NULL THEN '系統紀錄資料夾與備份輸出路徑都寫不進去，沒有歸檔。' END,
                          CASE WHEN s.finish_id IS NOT NULL AND s.archive IS NULL AND s.miss_id IS NULL AND inspec.inspec_overlong(s.main) THEN '路徑裡有一層超過 Windows 的 255 字上限，沒有歸檔：' || s.main END,
                          CASE WHEN s.alerts IS NOT NULL THEN 'InSpec 訊息：' || s.alerts END), '') END AS note) AS t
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
),
bar AS (
    -- 條碼框的字：前後的空白與開頭的 | 去掉；含 _ 就擋下（每一欄清空），沒擋下就以 | 分段、每一段去掉前後的空白；
    -- 畫面上現在擋不擋：照條碼填欄位時看這一次的條碼，條碼跟著欄位時不擋，照畫面時維持畫面上的
    SELECT b.cut,
           CASE q.mode WHEN 'barcode' THEN strpos(b.cut, '_') > 0 WHEN 'fields' THEN false ELSE q.blocked END AS blocked,
           CASE WHEN strpos(b.cut, '_') > 0 OR b.cut = '' THEN '{}'::text[]
                ELSE ARRAY(SELECT inspec.inspec_trim(p.piece) FROM unnest(string_to_array(b.cut, '|')) WITH ORDINALITY AS p(piece, n) ORDER BY p.n) END AS parts
      FROM q
     CROSS JOIN LATERAL (SELECT regexp_replace(inspec.inspec_trim(q.barcode), '^\|+', '') AS cut) AS b
),
vals AS (
    -- 左邊每一個欄位這一次的值：照條碼填的（第一欄料號整理過），或畫面上打的（照欄位編號）
    SELECT c.key, c.position, c.name, c.mode,
           CASE WHEN q.mode = 'barcode'
                THEN CASE WHEN c.position = 1 AND coalesce(b.parts[1], '') <> '' THEN inspec.inspec_part(b.parts[1]) ELSE coalesce(b.parts[c.position], '') END
                ELSE coalesce((SELECT x.v ->> 'value' FROM jsonb_array_elements(q.vals) WITH ORDINALITY AS x(v, n)
                                WHERE (x.v ->> 'id')::integer = c.key ORDER BY x.n LIMIT 1), '') END AS value
      FROM cols AS c
     CROSS JOIN q
     CROSS JOIN bar AS b
),
tok AS (
    -- 找量測程式用的字：第一個欄位（料號）去掉前後的空白轉大寫，與整理過的（AB1-C45 → AB1-C）
    SELECT t.upper, inspec.inspec_part(t.upper) AS normal
      FROM (SELECT upper(inspec.inspec_trim((SELECT v.value FROM vals AS v WHERE v.position = 1))) AS upper) AS t
),
hits AS (
    -- 符合料號的量測程式：檔名同時含 SETUP 與料號（原樣或整理過的），不分大小寫，新的在上；at 是第幾支（0 起算）
    SELECT s.id, s.path, s.file_at, s.file_name, s.folder,
           (row_number() OVER (ORDER BY s.file_at DESC, s.id) - 1)::integer AS at
      FROM scanned AS s
     CROSS JOIN tok AS t
     WHERE t.upper <> ''
       AND upper(s.file_name) LIKE '%SETUP%'
       AND (strpos(upper(s.file_name), t.upper) > 0 OR strpos(upper(s.file_name), t.normal) > 0)
),
picked AS (
    -- 清單上選中的那一支：畫面上選著的還在清單上就是它（照條碼或欄位重找時不算），不然只有一支就是它
    SELECT coalesce((SELECT h.at FROM hits AS h CROSS JOIN q WHERE q.mode = '' AND h.id = q.selected),
                    (SELECT min(h.at) FROM hits AS h HAVING count(*) = 1)) AS at
),
marked AS (
    -- InSpec 寫入的內容裡 :BEGIN、:END 那兩行之間的每一段（自動匯出有開分隔時，跑一次寫一段）
    SELECT m.n, m.r[1] AS export
      FROM q
     CROSS JOIN LATERAL regexp_matches(coalesce(q.input, ''), '^:BEGIN\r??\n(.*?)^:END\r?$', 'gw') WITH ORDINALITY AS m(r, n)
),
blocks AS (
    -- InSpec 寫入的每一筆：照 :BEGIN、:END 切，沒有就整段當一筆；是空的、或有一筆寫了 :BEGIN 還沒寫 :END（InSpec 還在寫）就先不收；
    -- 每一筆屬於標題列「InSpec 視窗版 - 檔名」第一個「 - 」之後那一支量測程式（沒有就是空的）
    SELECT b.n, b.export,
           nullif(CASE WHEN strpos(q.win, ' - ') > 0 THEN inspec.inspec_trim(substr(q.win, strpos(q.win, ' - ') + 3)) ELSE '' END, '') AS title
      FROM q
     CROSS JOIN LATERAL (
          SELECT m.n, m.export FROM marked AS m
          UNION ALL
          SELECT 1, q.input WHERE NOT EXISTS (SELECT 1 FROM marked)) AS b
     WHERE q.input ~ '\S'
       AND (SELECT count(*) FROM regexp_matches(q.input, '^:BEGIN\r?$', 'gw')) <= (SELECT count(*) FROM marked)
),
typed AS (
    -- 設定頁上的每一列（畫面上的先後；新增還沒存的編號是 0）
    SELECT r.n, coalesce((r.x ->> 'id')::integer, 0) AS id, coalesce(r.x ->> 'name', '') AS name, coalesce(r.x ->> 'prompt', '') AS prompt,
           r.x ->> 'mode' AS mode, (r.x ->> 'editable')::boolean AS editable
      FROM q
     CROSS JOIN LATERAL jsonb_array_elements(q.typed_rows) WITH ORDINALITY AS r(x, n)
),
groups AS (
    -- 設定這一節的每一項（照設定代碼，欄位結構是 fields）在哪一群底下：路徑 paths、條碼與結果 barcode、欄位結構 fields
    SELECT g.setting_key, g.grp
      FROM (VALUES ('searchFolder', 'paths'), ('logFolder', 'paths'), ('backupFolder', 'paths'),
                   ('interval', 'barcode'), ('showResult', 'barcode'), ('fields', 'fields')) AS g(setting_key, grp)
),
probe AS (
    -- 平台設定的搜尋字有沒有搜到每一項：這一項與它那一群寫在畫面上的字、畫面上現在的值（路徑、條碼解析間隔、每一個欄位的名稱與提示），有一個含這個字就算，不分大小寫
    SELECT g.setting_key, g.grp, w.word,
           w.word <> '' AND strpos(lower(coalesce(q.words ->> g.setting_key, '') || ' ' || coalesce(q.words ->> g.grp, '') || ' '
                                         || coalesce(q.settings -> g.setting_key ->> 'path', '') || ' ' || coalesce(q.settings -> g.setting_key ->> 'number', '') || ' '
                                         || CASE WHEN g.setting_key = 'fields' THEN coalesce((SELECT string_agg(r.name || ' ' || r.prompt, ' ' ORDER BY r.n) FROM typed AS r), '') ELSE '' END),
                                   w.word) > 0 AS hit
      FROM groups AS g
     CROSS JOIN q
     CROSS JOIN LATERAL (SELECT lower(inspec.inspec_trim(q.query)) AS word) AS w
     WHERE q.query IS NOT NULL
),
kept AS (
    -- 留著的那幾項：搜到的；一項都沒搜到（或沒打字）就每一項都留著
    SELECT p.setting_key, p.grp FROM probe AS p WHERE p.hit OR NOT EXISTS (SELECT 1 FROM probe AS x WHERE x.hit)
),
seen AS (
    -- 這一次掃到的每一支量測程式
    SELECT f ->> 'Path' AS path, (f ->> 'Size')::numeric AS size, (f ->> 'At')::timestamp with time zone AS file_at
      FROM q
     CROSS JOIN LATERAL jsonb_array_elements(q.files) AS f
),
edited AS (
    -- 鎖定前還沒存的欄位：新的一列有名稱，或名稱、提示跟存著的不一樣；at 是它在這幾列裡排第幾（0 起算）
    SELECT r.*, (row_number() OVER (ORDER BY r.n) - 1)::integer AS at
      FROM typed AS r
     WHERE CASE WHEN r.id = 0 THEN inspec.inspec_trim(r.name) <> ''
                ELSE EXISTS (SELECT 1 FROM cols AS c
                              WHERE c.key = r.id
                                AND (c.name IS DISTINCT FROM inspec.inspec_trim(r.name) OR c.prompt IS DISTINCT FROM inspec.inspec_trim(r.prompt))) END
),
deeds AS (
    -- 要記進 inspec 的每一件事（整列的 JSON）與它存的是哪一項（設定代碼，欄位結構是 fields），照 q.save 列
    -- setting：改的那一項跟存著的不一樣才記
    SELECT 1 AS n,
           jsonb_build_object('type', 'setting', 'setting_key', s.setting_key, 'enabled', s.enabled, 'number', s.number, 'path', nullif(s.path, '')) AS deed,
           s.setting_key AS saved_key
      FROM q
     CROSS JOIN LATERAL (SELECT q.setting ->> 'setting_key' AS setting_key, (q.setting ->> 'enabled')::boolean AS enabled,
                                (q.setting ->> 'number')::numeric AS number, inspec.inspec_trim(q.setting ->> 'path') AS path) AS s
     WHERE q.save = 'setting'
       AND NOT EXISTS (SELECT 1 FROM cfg AS c
                        WHERE c.setting_key = s.setting_key
                          AND inspec.inspec_trim(c.path) = s.path
                          AND c.enabled IS NOT DISTINCT FROM s.enabled
                          AND c.number IS NOT DISTINCT FROM s.number)
    UNION ALL
    -- row：改了一個欄位，名稱有字就寫下整個欄位（新的排在最後，已經有的照它存著的先後）；名稱清空、而且已經存過就是移除
    SELECT r.n,
           CASE WHEN inspec.inspec_trim(r.name) <> ''
                THEN jsonb_build_object('type', 'field', 'ref_id', nullif(r.id, 0), 'name', inspec.inspec_trim(r.name), 'prompt', inspec.inspec_trim(r.prompt),
                                        'mode', r.mode, 'editable', r.editable,
                                        'sort', CASE WHEN r.id = 0 THEN x.next_sort ELSE coalesce((SELECT c.sort FROM cols AS c WHERE c.key = r.id), 1) END)
                ELSE jsonb_build_object('type', 'drop', 'ref_id', r.id) END,
           'fields'
      FROM typed AS r
     CROSS JOIN nxt AS x
     CROSS JOIN q
     WHERE q.save = 'row'
       AND (inspec.inspec_trim(r.name) <> '' OR r.id <> 0)
    UNION ALL
    -- flush：鎖定前，路徑框裡的字跟存著的不一樣就記
    SELECT k.n,
           jsonb_build_object('type', 'setting', 'setting_key', k.setting_key, 'path', nullif(inspec.inspec_trim(q.settings -> k.setting_key ->> 'path'), '')),
           k.setting_key
      FROM (VALUES (1, 'searchFolder'), (2, 'logFolder'), (3, 'backupFolder')) AS k(n, setting_key)
     CROSS JOIN q
     WHERE q.save = 'flush'
       AND q.settings ? k.setting_key
       AND inspec.inspec_trim(q.settings -> k.setting_key ->> 'path') <> coalesce((SELECT inspec.inspec_trim(c.path) FROM cfg AS c WHERE c.setting_key = k.setting_key), '')
    UNION ALL
    -- flush：鎖定前還沒存的欄位，名稱清空的是移除；新的照畫面上的先後排在最後
    SELECT 10 + r.n,
           CASE WHEN inspec.inspec_trim(r.name) = '' THEN jsonb_build_object('type', 'drop', 'ref_id', r.id)
                ELSE jsonb_build_object('type', 'field', 'ref_id', nullif(r.id, 0), 'name', inspec.inspec_trim(r.name), 'prompt', inspec.inspec_trim(r.prompt),
                                        'mode', r.mode, 'editable', r.editable,
                                        'sort', CASE WHEN r.id = 0 THEN x.next_sort + r.at ELSE (SELECT c.sort FROM cols AS c WHERE c.key = r.id) END) END,
           'fields'
      FROM edited AS r
     CROSS JOIN nxt AS x
     CROSS JOIN q
     WHERE q.save = 'flush'
    UNION ALL
    -- move：跟上面（或下面）那一欄換先後，兩欄都整個寫下來
    SELECT m.n,
           jsonb_build_object('type', 'field', 'ref_id', m.key, 'name', m.name, 'prompt', m.prompt, 'mode', m.mode, 'editable', m.editable, 'sort', m.sort),
           'fields'
      FROM q
     CROSS JOIN LATERAL (
          SELECT 1 AS n, h.key, h.name, h.prompt, h.mode, h.editable, o.sort
            FROM colx AS h JOIN colx AS o ON o.key = CASE WHEN q.up THEN h.up_id ELSE h.down_id END
           WHERE h.key = q.move
          UNION ALL
          SELECT 2, o.key, o.name, o.prompt, o.mode, o.editable, h.sort
            FROM colx AS h JOIN colx AS o ON o.key = CASE WHEN q.up THEN h.up_id ELSE h.down_id END
           WHERE h.key = q.move) AS m
     WHERE q.save = 'move'
    UNION ALL
    -- drop：移除一個存過的欄位
    SELECT 1, jsonb_build_object('type', 'drop', 'ref_id', q.dropped), 'fields'
      FROM q
     WHERE q.save = 'drop'
       AND q.dropped <> 0
    UNION ALL
    -- export：歸檔視窗按下歸檔，先記操作員確認的事：選了檔或自己打了路徑，與確認的料號
    SELECT e.n, e.deed, NULL
      FROM q
     CROSS JOIN LATERAL (
          SELECT 1 AS n, jsonb_build_object('type', 'pick', 'ref_id', q.item, 'path', inspec.inspec_trim(q.target)) AS deed WHERE q.how = 'picked'
          UNION ALL
          SELECT 1, jsonb_build_object('type', 'path', 'ref_id', q.item, 'path', inspec.inspec_trim(q.target)) WHERE q.how = 'typed'
          UNION ALL
          SELECT 2, jsonb_build_object('type', 'part', 'ref_id', q.item, 'value', inspec.inspec_trim(q.part))) AS e
     WHERE q.save = 'export'
    UNION ALL
    -- scan：掃了一次搜尋資料夾（設定現在的那一個）
    SELECT 1, jsonb_build_object('type', 'scan', 'path', nullif(inspec.inspec_trim(o.search_folder), '')), NULL
      FROM q
     CROSS JOIN opt AS o
     WHERE q.save = 'scan'
    UNION ALL
    -- found：這一次掃到的量測程式只記新的（現在沒有這個路徑、或修改時刻不一樣的），現在有、這一次沒掃到的記不見了；都指向那一次 scan
    SELECT 1,
           jsonb_build_object('type', 'program', 'ref_id', q.id, 'path', n.path, 'number', n.size,
                              'file_at', to_char(n.file_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"')),
           NULL
      FROM seen AS n
     CROSS JOIN q
     WHERE q.save = 'found'
       AND NOT EXISTS (SELECT 1 FROM scanned AS h WHERE h.path = n.path AND h.file_at = n.file_at)
    UNION ALL
    SELECT 2, jsonb_build_object('type', 'gone', 'ref_id', q.id, 'path', h.path), NULL
      FROM scanned AS h
     CROSS JOIN q
     WHERE q.save = 'found'
       AND NOT EXISTS (SELECT 1 FROM seen AS n WHERE n.path = h.path)
),
out AS (
    -- state：一列
    SELECT 'state' AS type, 0 AS id, 0::numeric AS ord,
           jsonb_build_object(
               'input_file', inspec.inspec_trim(o.input_file),
               'search_folder', inspec.inspec_trim(o.search_folder),
               'interval', o.interval,
               'left_width', o.left_width,
               'recent_layout', o.recent_layout,
               'barcode', CASE q.mode WHEN 'fields' THEN coalesce('|' || nullif(rtrim((SELECT string_agg(inspec.inspec_trim(v.value), '|' ORDER BY v.position) FROM vals AS v), '|'), ''), '')
                                      ELSE q.barcode END,
               'blocked', b.blocked,
               'barcode_fault', CASE WHEN b.blocked THEN '條碼裡有不允許的字元「_」，沒有填入欄位。' END,
               'hint', CASE WHEN t.upper = '' THEN 'part' WHEN NOT EXISTS (SELECT 1 FROM hits) THEN 'none' ELSE '' END,
               'tokens_text', CASE WHEN t.upper = '' THEN '' WHEN t.normal = t.upper THEN t.upper ELSE t.upper || '」或「' || t.normal END,
               'chosen_at', (SELECT p.at FROM picked AS p),
               'run_count', (SELECT count(*) FROM outcomes),
               'pending', coalesce(w.first_id, 0),
               'field_saved', coalesce((SELECT '已儲存 ' || count(*) || ' 個欄位 · ' || to_char(max(z.at), 'HH24:MI')
                                          FROM cols AS c
                                         CROSS JOIN (SELECT max(e.created_at) AS at FROM inspec.inspec AS e WHERE e.type IN ('field', 'drop')) AS z
                                        HAVING count(*) > 0), ''),
               'found', CASE WHEN q.query IS NULL THEN NULL
                             WHEN lower(inspec.inspec_trim(q.query)) = '' THEN (SELECT count(*) FROM groups)
                             ELSE (SELECT count(*) FROM probe AS p WHERE p.hit) END,
               'fields', coalesce((SELECT jsonb_object_agg(x.v ->> 'name', inspec.inspec_trim(x.v ->> 'value') ORDER BY x.n)
                                     FROM jsonb_array_elements(q.vals) WITH ORDINALITY AS x(v, n)), '{}'::jsonb),
               'fault', CASE WHEN q.program IS NULL THEN NULL
                             WHEN EXISTS (SELECT 1 FROM vals AS v WHERE v.mode = 'fill' AND inspec.inspec_trim(v.value) = '')
                             THEN '請先填好 ' || (SELECT string_agg(v.name, '、' ORDER BY v.position) FROM vals AS v WHERE v.mode = 'fill' AND inspec.inspec_trim(v.value) = '')
                             WHEN length(coalesce(q.program_text, '')) <= 2 THEN '「' || q.program || '」不存在或是空的程式' END,
               'copy_text', CASE WHEN q.program_text IS NOT NULL THEN
                   -- 執行副本：換行一律 CRLF；自動匯出指到 InSpec 寫入的檔（跟操作員自己跑同一個出口）、打開、分隔、Unicode
                   regexp_replace(regexp_replace(regexp_replace(regexp_replace(regexp_replace(q.program_text,
                       '\r?\n', E'\r\n', 'g'),
                       '\(AutoExpFile "[^"]*"\)', '(AutoExpFile "' || replace(inspec.inspec_trim(o.input_file), '\', '\\') || '")', 'g'),
                       '\(AutoExpFileInf \(\(Enab \d\)', '(AutoExpFileInf ((Enab 1)', 'g'),
                       '(\(AutoExpFileInf \(\(Enab 1\) \(ReTm \d\) \(Conf \d\) \(FrmInf \(\()RunSep \d\)', '\1RunSep 1)', 'g'),
                       '(\(AutoExpFileInf \(\(Enab 1\) \(ReTm \d\) \(Conf \d\) \(FrmInf \(\(RunSep \d\) )\(Unicode \d\)', '\1(Unicode 1)', 'g') END,
               'blank', EXISTS (SELECT 1 FROM blocks)) AS j
      FROM q
     CROSS JOIN opt AS o
     CROSS JOIN bar AS b
     CROSS JOIN tok AS t
     CROSS JOIN waiting AS w
    UNION ALL
    -- setting：每一項設定現在的值（每一項最後寫下的那一列）
    SELECT 'setting', c.id, 0,
           jsonb_build_object('setting_key', c.setting_key, 'enabled', c.enabled, 'number', c.number, 'path', c.path, 'value', c.value,
                              'saved_text', '已儲存 ' || to_char(c.created_at, 'HH24:MI'))
      FROM cfg AS c
    UNION ALL
    -- field：還在的每一個欄位，照先後；這一次的值，與最近執行裡它那一欄（代碼 field{編號}，取值從 values 往下走第幾步 next）
    SELECT 'field', c.key, c.position,
           jsonb_build_object('name', c.name, 'prompt', c.prompt, 'mode', c.mode, 'editable', c.editable, 'position', c.position,
                              'up_id', c.up_id, 'down_id', c.down_id, 'value', v.value,
                              'key', 'field' || c.key, 'path', 'values.' || repeat('next.', c.position - 1) || 'value')
      FROM colx AS c
      JOIN vals AS v ON v.key = c.key
    UNION ALL
    -- row：設定頁上的每一列，照畫面上的先後；能不能上下移照它存著的那一欄（還沒存過的不能）
    SELECT 'row', r.id, r.n, jsonb_build_object('up_id', c.up_id, 'down_id', c.down_id)
      FROM typed AS r
      LEFT JOIN colx AS c ON c.key = r.id
    UNION ALL
    -- program：符合料號的量測程式，新的在上
    SELECT 'program', h.id, h.at,
           jsonb_build_object('program_name', h.file_name, 'path', h.path, 'folder', h.folder, 'changed_text', to_char(h.file_at, 'YYYY-MM-DD HH24:MI'))
      FROM hits AS h
    UNION ALL
    -- recent：最近執行看的那幾天裡搜得到的每一次，新的在上；每一個欄位的值一格接一格（共用表格照欄的 path 往下取）
    SELECT 'recent', s.id, -extract(epoch FROM s.at)::numeric,
           jsonb_build_object('time_text', s.time_text, 'program_name', s.program_name,
                              'values', (SELECT (coalesce(string_agg('{"value":' || to_json(x.value)::text || ',"next":', '' ORDER BY x.n), '') || 'null' || repeat('}', count(*)::integer))::jsonb
                                           FROM unnest(s.field_values) WITH ORDINALITY AS x(value, n)),
                              'seconds_text', coalesce(s.seconds, ''), 'archive_mark', s.mark,
                              'archive_ink', CASE WHEN s.archive IS NULL THEN 'Danger' END)
      FROM told AS s
     CROSS JOIN q
     WHERE q.recent
       AND (q.from_day IS NULL OR s.day >= q.from_day)
       AND (q.to_day IS NULL OR s.day <= q.to_day)
       AND (q.word = '' OR strpos(s.search_key, q.word) > 0)
    UNION ALL
    -- run：照編號看的那一次執行（或寫入是這一筆的那一次、InSpec 自己寫入的那一筆）：副本、自動歸檔寫去哪裡、量測程式上方那一行、記進日誌的那一句、在歸檔視窗改存到備份的原因
    SELECT 'run', s.id, 0,
           jsonb_build_object('write_id', s.write_id, 'stopped', s.stopped,
                              'copy_path', CASE WHEN s.run_id IS NOT NULL THEN inspec.inspec_join(regexp_replace(inspec.inspec_trim(s.input_file), '[\\/][^\\/]*$', ''), 'run_' || s.run_id || '.iwp') END,
                              'targets', to_jsonb(s.auto_targets), 'export', s.export,
                              'archiving', s.write_id IS NOT NULL AND NOT s.stopped AND cardinality(s.auto_targets) > 0,
                              'kind', CASE WHEN s.archive IS NOT NULL THEN 'success' ELSE 'error' END,
                              'status_text', s.status_text, 'archived', s.archive IS NOT NULL,
                              'fault', nullif(concat_ws(' ', s.status_text, s.refused), ''),
                              'saved_note', s.saved_note, 'finished', s.saved_note IS NOT NULL AND w.total = 0,
                              'pending_count', w.total)
      FROM told AS s
     CROSS JOIN q
     CROSS JOIN waiting AS w
     WHERE q.id <> 0
       AND (s.id = q.id OR s.write_id = q.id)
    UNION ALL
    -- result：那一次跑完要蓋上的結果（按了停止不蓋；沒歸檔一定蓋，歸檔了照「跑完顯示結果」），與左下角勾選框現在勾著沒有
    SELECT 'result', s.id, 0,
           jsonb_build_object('archived', s.archive IS NOT NULL,
                              'enabled', s.show_result,
                              'title', CASE WHEN s.archive IS NOT NULL THEN '已歸檔' ELSE '沒有歸檔' END,
                              'elapsed_text', coalesce(s.seconds || ' 秒', ''),
                              'archive_text', coalesce(s.archive, '—'),
                              'started_text', to_char(s.at, 'YYYY-MM-DD HH24:MI:SS'),
                              'note', s.note,
                              'aborted', NOT s.stopped AND s.aborted_at IS NOT NULL)
      FROM told AS s
     CROSS JOIN q
     WHERE q.id <> 0
       AND (s.id = q.id OR s.write_id = q.id)
       AND NOT s.stopped
       AND (s.archive IS NULL OR s.show_result)
    UNION ALL
    -- prompt：那一次執行 InSpec 問的每一個提示，照問的先後；name 是提示相同的那一個欄位，沒有就是提示文字
    SELECT 'prompt', p.id, p.id,
           jsonb_build_object('ref_id', p.ref_id, 'name', coalesce(c.name, p.prompt), 'value_text', coalesce(nullif(p.value, ''), '—'))
      FROM ev AS p
     CROSS JOIN q
      LEFT JOIN LATERAL (SELECT c.name FROM cols AS c WHERE upper(c.prompt) = upper(p.prompt) ORDER BY c.position LIMIT 1) AS c ON true
     WHERE p.type = 'prompt'
       AND q.id <> 0
       AND p.ref_id = q.id
    UNION ALL
    -- pending：歸檔視窗的那一筆（交了編號就是那一筆，不然是先寫入的那一筆），還等著歸檔才有
    SELECT 'pending', s.write_id, s.write_id,
           jsonb_build_object('ref_id', s.run_id, 'written_text', to_char(s.written_at, 'HH24:MI:SS'), 'program_name', s.program_name,
                              'pending_count', w.total, 'target', s.target, 'part', s.manual_part, 'export', s.export,
                              'targets', to_jsonb(s.manual_targets), 'archiving', cardinality(s.manual_targets) > 0,
                              'fault', CASE WHEN s.target = '' THEN '路徑是空的：填上料號，或在路徑直接打要存的檔。'
                                            WHEN cardinality(s.manual_targets) = 0 THEN '路徑裡有一層超過 Windows 的 255 字上限，沒有歸檔。'
                                            WHEN s.miss_id > coalesce(s.edit_id, 0) THEN '找不到 ' || array_to_string(ARRAY[nullif(s.target, ''), nullif(s.fallback, '')], '、') || ' 所在的磁碟或網路資料夾，沒有歸檔。' END,
                              'same', s.write_id = q.shown)
      FROM spots AS s
     CROSS JOIN q
     CROSS JOIN waiting AS w
     WHERE s.pending
       AND s.write_id = CASE WHEN q.item <> 0 THEN q.item ELSE w.first_id END
    UNION ALL
    -- open：按下執行之後還沒收尾的每一次（只看資料庫裡的）
    SELECT 'open', u.id, u.id, '{}'::jsonb
      FROM unended AS u
    UNION ALL
    -- match：InSpec 問的提示文字相同（不分大小寫）的第一個欄位、它按下執行時的值，與要不要先讓操作員確認（先確認再填、而且有值）；沒有相同的是空的
    SELECT 'match', 0, 0,
           jsonb_build_object('name', coalesce(m.name, ''), 'value', coalesce(m.value, ''), 'confirm', coalesce(m.mode = 'confirm' AND m.value <> '', false))
      FROM q
      LEFT JOIN LATERAL (
           SELECT c.name, c.mode, inspec.inspec_trim((q.vals -> (c.position - 1)) ->> 'value') AS value
             FROM cols AS c
            WHERE upper(c.prompt) = upper(q.prompt) OR q.prompt = ''
            ORDER BY c.position
            LIMIT 1) AS m ON true
     WHERE q.prompt IS NOT NULL
    UNION ALL
    -- block：InSpec 寫入的每一筆，照寫的先後
    SELECT 'block', 0, b.n, jsonb_build_object('export', b.export, 'title', b.title)
      FROM blocks AS b
    UNION ALL
    -- find：設定這一節的每一項、每一群看不看得到（留著的那幾項，與它們所在的那幾群）
    SELECT 'find', 0, 0, jsonb_build_object('setting_key', x.setting_key, 'shown', x.shown)
      FROM (SELECT g.setting_key, EXISTS (SELECT 1 FROM kept AS k WHERE k.setting_key = g.setting_key) AS shown FROM groups AS g
            UNION
            SELECT g.grp, EXISTS (SELECT 1 FROM kept AS k WHERE k.grp = g.grp) FROM groups AS g) AS x
     CROSS JOIN q
     WHERE q.query IS NOT NULL
    UNION ALL
    -- deed：要記進 inspec 的每一件事，照要寫的先後
    SELECT 'deed', 0, d.n, jsonb_build_object('deed', d.deed, 'saved_key', d.saved_key)
      FROM deeds AS d
    UNION ALL
    -- keep：現在的樣子還要用、封存先不帶走的每一列（inspec 的流水號）；只在沒交畫面上的值時列
    SELECT 'keep', h.id, h.id, '{}'::jsonb
      FROM held AS h
     CROSS JOIN q
     WHERE q.bare
)
SELECT (o.type)::character varying(7) AS type,
       (o.id)::integer AS id,
       (o.ord)::numeric AS ord,
       (o.j ->> 'ref_id')::integer AS ref_id,
       (o.j ->> 'setting_key')::character varying(12) AS setting_key,
       (o.j ->> 'enabled')::boolean AS enabled,
       (o.j ->> 'number')::numeric AS number,
       (o.j ->> 'path')::character varying(32767) AS path,
       (o.j ->> 'value')::text AS value,
       (o.j ->> 'saved_text')::character varying(16) AS saved_text,
       (o.j ->> 'name')::character varying(50) AS name,
       (o.j ->> 'prompt')::character varying(255) AS prompt,
       (o.j ->> 'mode')::character varying(7) AS mode,
       (o.j ->> 'editable')::boolean AS editable,
       (o.j ->> 'position')::integer AS position,
       (o.j ->> 'up_id')::integer AS up_id,
       (o.j ->> 'down_id')::integer AS down_id,
       (o.j ->> 'key')::character varying(16) AS key,
       (o.j ->> 'program_name')::character varying(32767) AS program_name,
       (o.j ->> 'folder')::character varying(32767) AS folder,
       (o.j ->> 'changed_text')::character varying(16) AS changed_text,
       (o.j ->> 'time_text')::character varying(16) AS time_text,
       (o.j -> 'values')::jsonb AS "values",
       (o.j ->> 'seconds_text')::character varying(16) AS seconds_text,
       (o.j ->> 'archive_mark')::character varying(16) AS archive_mark,
       (o.j ->> 'archive_ink')::character varying(9) AS archive_ink,
       (o.j ->> 'write_id')::integer AS write_id,
       (o.j ->> 'stopped')::boolean AS stopped,
       (o.j ->> 'copy_path')::character varying(32767) AS copy_path,
       (CASE WHEN jsonb_typeof(o.j -> 'targets') = 'array' THEN ARRAY(SELECT jsonb_array_elements_text(o.j -> 'targets')) END)::text[] AS targets,
       (o.j ->> 'export')::text AS export,
       (o.j ->> 'archiving')::boolean AS archiving,
       (o.j ->> 'kind')::character varying(7) AS kind,
       (o.j ->> 'status_text')::text AS status_text,
       (o.j ->> 'archived')::boolean AS archived,
       (o.j ->> 'saved_note')::text AS saved_note,
       (o.j ->> 'finished')::boolean AS finished,
       (o.j ->> 'pending_count')::integer AS pending_count,
       (o.j ->> 'title')::character varying(260) AS title,
       (o.j ->> 'elapsed_text')::character varying(16) AS elapsed_text,
       (o.j ->> 'archive_text')::character varying(32767) AS archive_text,
       (o.j ->> 'started_text')::character varying(19) AS started_text,
       (o.j ->> 'note')::text AS note,
       (o.j ->> 'aborted')::boolean AS aborted,
       (o.j ->> 'value_text')::text AS value_text,
       (o.j ->> 'written_text')::character varying(8) AS written_text,
       (o.j ->> 'target')::character varying(32767) AS target,
       (o.j ->> 'part')::text AS part,
       (o.j ->> 'fault')::text AS fault,
       (o.j ->> 'same')::boolean AS same,
       (o.j -> 'deed')::jsonb AS deed,
       (o.j ->> 'saved_key')::character varying(12) AS saved_key,
       (o.j ->> 'shown')::boolean AS shown,
       (o.j ->> 'confirm')::boolean AS confirm,
       (o.j ->> 'input_file')::character varying(32767) AS input_file,
       (o.j ->> 'search_folder')::character varying(32767) AS search_folder,
       (o.j ->> 'interval')::numeric AS interval,
       (o.j ->> 'left_width')::numeric AS left_width,
       (o.j ->> 'recent_layout')::text AS recent_layout,
       (o.j ->> 'barcode')::text AS barcode,
       (o.j ->> 'blocked')::boolean AS blocked,
       (o.j ->> 'barcode_fault')::text AS barcode_fault,
       (o.j ->> 'hint')::character varying(4) AS hint,
       (o.j ->> 'tokens_text')::text AS tokens_text,
       (o.j ->> 'chosen_at')::integer AS chosen_at,
       (o.j ->> 'run_count')::integer AS run_count,
       (o.j ->> 'pending')::integer AS pending,
       (o.j ->> 'field_saved')::character varying(40) AS field_saved,
       (o.j ->> 'found')::integer AS found,
       (o.j -> 'fields')::jsonb AS fields,
       (o.j ->> 'copy_text')::text AS copy_text,
       (o.j ->> 'blank')::boolean AS blank
  FROM out AS o;

-- view 用查詢的人自己的權限讀表：程式帳號讀 inspec 時，列級安全照它的帳號擋
\if :invoker
ALTER VIEW inspec.vw_inspec SET (security_invoker = true);
\endif

-- 程式帳號（helix_app）讀這一支
GRANT SELECT ON inspec.vw_inspec TO helix_app;

COMMENT ON VIEW inspec.vw_inspec IS 'InSpecTool：從 inspec 記下的每一件事，照畫面上的值算出每一個畫面要的列（紀錄接上這一次查詢交進來的封存列）。state 一列（設定現在的值、條碼、找量測程式的字、選中第幾支、一共幾次、等著歸檔的第一筆、執行開不開得了、執行副本、每一格的值、設定搜到幾項）；setting 每一項設定；field 還在的每一個欄位，照順序；row 設定頁上每一列能不能上下移；program 符合料號的量測程式，新的在上；recent 最近執行搜得到的每一次，新的在上；run 照編號看的那一次；result 那一次跑完要蓋上的結果；prompt 那一次問的每一個提示；pending 歸檔視窗的那一筆；open 還沒收尾的每一次執行；match InSpec 的提示對到的欄位；block InSpec 寫入的一筆；find 設定搜尋後每一項、每一群看不看得到；deed 要記進 inspec 的一件事；keep 封存先不帶走的每一列（只在沒交畫面上的值時列）。畫面上的值由 Store 在同一個交易裡用 set_config(''inspec.ask'', …, true) 交進來';

COMMENT ON COLUMN inspec.vw_inspec.type IS 'state、setting、field、row、program、recent、run、result、prompt、pending、open、match、block、find、deed、keep（見 view 的說明）';

COMMENT ON COLUMN inspec.vw_inspec.id IS '[setting][program][prompt] inspec 那一列的流水號；[field] 這個欄位的編號（它第一次寫下的那一列）；[row] 那一列的欄位編號，還沒存過是 0；[recent][run][result] 按下執行那一列，InSpec 自己寫入是寫入那一列；[pending] 寫入那一列；[open] 按下執行那一列；[keep] 先留在資料庫的那一列；[state][match][block][find][deed] 0';

COMMENT ON COLUMN inspec.vw_inspec.ord IS '同一種列裡的先後（Store 照它排，一樣的照 id）：[field] 第幾欄；[row] 畫面上第幾列；[program] 第幾支（0 起算，新的在前）；[recent] 新的在前；[pending][open][prompt][keep] 先發生的在前；[block][deed] 照寫的先後';

COMMENT ON COLUMN inspec.vw_inspec.ref_id IS '[prompt] 哪一次執行；[pending] 哪一次執行，InSpec 自己寫入是空的';

COMMENT ON COLUMN inspec.vw_inspec.setting_key IS '[setting] 哪一項（見 inspec.setting_key）；[find] 設定代碼（欄位結構是 fields）或群組代碼（paths、barcode、fields）';

COMMENT ON COLUMN inspec.vw_inspec.enabled IS '[setting] 開關類的值（showResult）；[result] 「跑完顯示結果」現在開著沒有（結果左下角的勾選框照它勾）';

COMMENT ON COLUMN inspec.vw_inspec.number IS '[setting] 數字類的值：interval 條碼解析間隔（毫秒）、leftWidth 量測頁左欄寬 px';

COMMENT ON COLUMN inspec.vw_inspec.path IS '[setting] 路徑類的值，清掉是空的；[program] 量測程式完整路徑；[field] 最近執行裡這一欄取值的路徑：從 values 往下走第幾步 next，最後取 value';

COMMENT ON COLUMN inspec.vw_inspec.value IS '[setting] 文字類的值：recentLayout 最近執行那張表的版面；[field] 這一次的值（照條碼填的，或畫面上打的）；[match] 對到的欄位按下執行時的值，沒對到是空字串';

COMMENT ON COLUMN inspec.vw_inspec.saved_text IS '[setting] 已儲存 HH24:MI（最後一次改這一項的時刻）';

COMMENT ON COLUMN inspec.vw_inspec.name IS '[field] 欄位名稱；[prompt] 提示相同（不分大小寫）的那一個欄位的名稱，沒有就是提示文字；[match] 對到的欄位名稱，沒對到是空字串';

COMMENT ON COLUMN inspec.vw_inspec.prompt IS '[field] 對應的 InSpec 提示文字';

COMMENT ON COLUMN inspec.vw_inspec.mode IS '[field] fill＝直接填；confirm＝先確認再填';

COMMENT ON COLUMN inspec.vw_inspec.editable IS '[field] 量測頁上可否改';

COMMENT ON COLUMN inspec.vw_inspec.position IS '[field] 第幾欄，從 1 起算，也是條碼的第幾段；第 1 欄是料號（找量測程式、整理大小寫），第 1～3 欄是料號、批號、壓合（組歸檔路徑）';

COMMENT ON COLUMN inspec.vw_inspec.up_id IS '[field][row] 上面那一欄的編號；第一欄、還沒存過的新的一列是空的（不能上移）';

COMMENT ON COLUMN inspec.vw_inspec.down_id IS '[field][row] 下面那一欄的編號；最後一欄、還沒存過的新的一列是空的（不能下移）';

COMMENT ON COLUMN inspec.vw_inspec.key IS '[field] 最近執行裡這一欄的代碼 field{欄位編號}，存版面用（改了名稱版面還對得上）';

COMMENT ON COLUMN inspec.vw_inspec.program_name IS '[program] 量測程式的檔名；[recent][pending] 這一次的量測程式檔名（InSpec 自己寫入是標題列上的名稱，搜尋資料夾找得到就是它的檔名），不知道是空的';

COMMENT ON COLUMN inspec.vw_inspec.folder IS '[program] 量測程式所在的資料夾（完整路徑），寫在檔名下面';

COMMENT ON COLUMN inspec.vw_inspec.changed_text IS '[program] 修改時刻 YYYY-MM-DD HH24:MI';

COMMENT ON COLUMN inspec.vw_inspec.time_text IS '[recent] 按下執行（InSpec 自己寫入是寫入）的時刻 YYYY-MM-DD HH24:MI';

COMMENT ON COLUMN inspec.vw_inspec."values" IS '[recent] 每一個欄位這一次的值，照現在的欄位順序一格接一格：{"value": 第一欄, "next": {"value": 第二欄, "next": …}}，最後一格的 next 是 null；沒有值是空字串（表格寫破折號）';

COMMENT ON COLUMN inspec.vw_inspec.seconds_text IS '[recent] 從按下執行到跑完（或按了停止、InSpec 不見）幾秒，一位小數；沒有收尾、InSpec 自己寫入是空字串';

COMMENT ON COLUMN inspec.vw_inspec.archive_mark IS '[recent] 最近執行的歸檔那一格：已歸檔、沒有歸檔；按了停止是「沒有歸檔 · 已停止」';

COMMENT ON COLUMN inspec.vw_inspec.archive_ink IS '[recent] 歸檔那一格的字色：沒有歸檔是平台的 Danger，歸檔了是空的（跟著那一列）';

COMMENT ON COLUMN inspec.vw_inspec.write_id IS '[run] InSpec 寫出的那一筆（歸檔的事指向它）；InSpec 沒寫出東西是空的';

COMMENT ON COLUMN inspec.vw_inspec.stopped IS '[run] 按了停止';

COMMENT ON COLUMN inspec.vw_inspec.copy_path IS '[run] 這一次執行的副本 run_{編號}.iwp，放在 InSpec 寫入的檔旁邊；InSpec 自己寫入是空的';

COMMENT ON COLUMN inspec.vw_inspec.targets IS '[run] InSpecTool 跑完自動歸檔可以寫的檔；[pending] 歸檔視窗可以寫的檔；照先後是主要的、備份輸出路徑底下同樣的相對路徑，空的與有一層超過上限的不在裡面';

COMMENT ON COLUMN inspec.vw_inspec.export IS '[run][pending][block] InSpec 寫出的這一筆內容；沒寫出東西是空的';

COMMENT ON COLUMN inspec.vw_inspec.archiving IS '[run] 要自動歸檔：InSpec 寫出了東西、沒按停止、有可以寫的檔；[pending] 有可以寫的檔';

COMMENT ON COLUMN inspec.vw_inspec.kind IS '[run] 這一次記進日誌的結果：歸檔了是 success，沒有歸檔是 error';

COMMENT ON COLUMN inspec.vw_inspec.status_text IS '[run] 跑完後量測程式標題旁那一行，也是日誌的訊息：已歸檔 {檔名}；InSpec 中途被關掉是「沒有歸檔 · InSpec 中途被關掉」；其他沒有歸檔是備註';

COMMENT ON COLUMN inspec.vw_inspec.archived IS '[run][result] 歸檔了';

COMMENT ON COLUMN inspec.vw_inspec.saved_note IS '[run] 在歸檔視窗歸檔、路徑寫不進去改存到備份的：原因與存到哪裡；不是是空的';

COMMENT ON COLUMN inspec.vw_inspec.finished IS '[run] 在歸檔視窗歸檔的最後一筆改存到備份了：視窗留著讓人看到，只剩關閉';

COMMENT ON COLUMN inspec.vw_inspec.pending_count IS '[run][pending] 現在一共有幾筆等著歸檔';

COMMENT ON COLUMN inspec.vw_inspec.title IS '[result] 跑完的結果的標題：已歸檔／沒有歸檔；[block] 寫入當下 InSpec 標題列上開著的量測程式名稱，沒開著是空的';

COMMENT ON COLUMN inspec.vw_inspec.elapsed_text IS '[result] 跑完的結果標題旁的秒數「9.6 秒」；沒有收尾是空字串';

COMMENT ON COLUMN inspec.vw_inspec.archive_text IS '[result] 寫進去的歸檔檔；沒歸檔是破折號';

COMMENT ON COLUMN inspec.vw_inspec.started_text IS '[result] 按下執行的時刻 YYYY-MM-DD HH24:MI:SS';

COMMENT ON COLUMN inspec.vw_inspec.note IS '[result] 備註，也是 InSpec 中途被關掉時的原因：沒執行、沒歸檔（按了停止、InSpec 中途被關掉、缺料號批號壓合的哪幾項、找不到路徑…）、改寫備份路徑的原因與 InSpec 跳出的訊息；沒有是空的';

COMMENT ON COLUMN inspec.vw_inspec.aborted IS '[result] InSpec 中途被關掉（跑完之前就不見，不是按了停止）：跑完的結果只寫原因與時間';

COMMENT ON COLUMN inspec.vw_inspec.value_text IS '[prompt] 填進 InSpec 的值；沒填是破折號';

COMMENT ON COLUMN inspec.vw_inspec.written_text IS '[pending] InSpec 寫入的時刻 HH24:MI:SS（歸檔視窗標題下那一行）';

COMMENT ON COLUMN inspec.vw_inspec.target IS '[pending] 歸檔視窗的路徑：操作員打的或選的檔，沒有就照料號算；料號是空的就是空字串';

COMMENT ON COLUMN inspec.vw_inspec.part IS '[pending] 歸檔視窗的料號：操作員最後一次改的或選檔帶出的，沒有就是這一筆的料號';

COMMENT ON COLUMN inspec.vw_inspec.fault IS '[pending] 歸檔視窗寫不成的原因（路徑是空的、有一層超過上限、上一次找不到磁碟而且之後沒改過），沒有是空的；[state] 執行開不了的原因（「直接填」的欄位空著、量測程式不在或是空的），交了要執行的量測程式才有；[run] 這一次記進日誌的那一句：量測程式上方那一行，後面接上落地時寫不進去的每一個檔系統回報的原文';

COMMENT ON COLUMN inspec.vw_inspec.same IS '[pending] 這一筆就是歸檔視窗上現在那一筆：畫面上打的路徑、料號留著';

COMMENT ON COLUMN inspec.vw_inspec.deed IS '[deed] 要記進 inspec 的那一列（欄名照 inspec 的 JSON），程式照它整列寫進去';

COMMENT ON COLUMN inspec.vw_inspec.saved_key IS '[deed] 這一件存的是哪一項：設定代碼，欄位結構是 fields；歸檔視窗與掃搜尋資料夾的是空的';

COMMENT ON COLUMN inspec.vw_inspec.shown IS '[find] 平台設定的搜尋篩過之後看不看得到';

COMMENT ON COLUMN inspec.vw_inspec.confirm IS '[match] 先讓操作員確認再填：對到的欄位是先確認再填，而且有值';

COMMENT ON COLUMN inspec.vw_inspec.input_file IS '[state] InSpec 寫入的檔（量測程式的自動匯出指到這裡）';

COMMENT ON COLUMN inspec.vw_inspec.search_folder IS '[state] 搜尋資料夾；還沒選是空字串';

COMMENT ON COLUMN inspec.vw_inspec.interval IS '[state] 條碼解析間隔：條碼停止輸入多久後開始解析，毫秒';

COMMENT ON COLUMN inspec.vw_inspec.left_width IS '[state] 量測頁左欄上次拖到多寬，px';

COMMENT ON COLUMN inspec.vw_inspec.recent_layout IS '[state] 最近執行那張表上次調成的版面；沒調過是空字串';

COMMENT ON COLUMN inspec.vw_inspec.barcode IS '[state] 條碼框的字：照條碼填欄位、照畫面時是條碼框原樣；條碼跟著欄位時是每一格的值以 | 接起來（前面加 |，後面沒填的不補，全空是空字串）';

COMMENT ON COLUMN inspec.vw_inspec.blocked IS '[state] 條碼含不允許的字元 _，擋下（每一欄清空）';

COMMENT ON COLUMN inspec.vw_inspec.barcode_fault IS '[state] 條碼擋下時寫在條碼下面的那一句（條碼含 _）；沒擋下是空的';

COMMENT ON COLUMN inspec.vw_inspec.hint IS '[state] 量測程式清單是空的為什麼：part 第一個欄位還沒有值、none 搜尋資料夾裡沒有符合的檔、空字串有結果';

COMMENT ON COLUMN inspec.vw_inspec.tokens_text IS '[state] 用來找量測程式的字，以「」或「」接起來（沒有符合的檔時那一行寫它）';

COMMENT ON COLUMN inspec.vw_inspec.chosen_at IS '[state] 清單上選中第幾支（0 起算，跟 program 的 ord 一樣）；沒有選中是空的';

COMMENT ON COLUMN inspec.vw_inspec.run_count IS '[state] 一共有幾次執行與 InSpec 自己寫入（含這一次交進來的封存列）；零時最近執行那一行寫還沒有執行紀錄';

COMMENT ON COLUMN inspec.vw_inspec.pending IS '[state] 等著歸檔的第一筆（先寫入的那一筆）的編號；沒有是 0';

COMMENT ON COLUMN inspec.vw_inspec.field_saved IS '[state] 已儲存 N 個欄位 · HH24:MI（最後一次改欄位結構的時刻）；一個欄位都沒有是空字串';

COMMENT ON COLUMN inspec.vw_inspec.found IS '[state] 平台設定的搜尋字搜到幾項：沒打字是一共幾項，一項都沒搜到是 0；沒交搜尋字是空的';

COMMENT ON COLUMN inspec.vw_inspec.fields IS '[state] 交進來的每一格的值（去掉前後的空白），欄位名稱 → 值；記一次執行、一筆寫入時照它寫';

COMMENT ON COLUMN inspec.vw_inspec.copy_text IS '[state] 執行副本的內容：原檔換成 CRLF，自動匯出指到 InSpec 寫入的檔、打開、分隔、Unicode；交了原檔的內容才有';

COMMENT ON COLUMN inspec.vw_inspec.blank IS '[state] 交進來的 InSpec 寫入的檔有寫完的內容（讀回來之後要清空）';
