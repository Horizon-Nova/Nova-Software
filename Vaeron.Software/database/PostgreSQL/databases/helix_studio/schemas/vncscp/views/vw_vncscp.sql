-- VNCSCP 主畫面：一種列一個 type，畫面只照 type 挑列、照 sort 排，每一格的字、照每一欄排用的值、能不能按、篩選與計數都在這裡算好
-- machine 要的那幾台機台（沒給編號是搜得到的，給了是那幾台，不管搜尋）；local 本機資料夾裡的每一項；browse、crumb、entry、reason 點選的那一台機台上的資料夾（正在看的那一個、位置的每一段、裡面的每一項、沒成功的可能原因）；
-- clash 下載時本機已有同名的每一個檔；event 符合搜尋與日期的每一次上傳、下載、連線、指令；pick 右邊選到的那一筆（選過的還在就是它，不然是最新一筆失敗，都沒有是最新一筆）；cause 它的可能原因一條一列；arrival 它是上傳或下載時的每一個檔；
-- summary 一列（總數、勾選、上傳與下載能不能按與按鈕下面那一行、分頁列右邊那一行、上次傳的那一批、正在傳的那一批、正在改的那一格與新增機台那一列打的字能不能存）；keep 封存先不帶走的列
-- 畫面上的值資料庫看不到：Store 查之前在同一個交易裡用 set_config('vncscp.ask', JSON, true) 交進來：
-- picked 勾了的每一台、query 機台的搜尋字、ids 只要這幾台、view 點選的那一台、word／from／to 紀錄的搜尋字與日期、pick 右邊選過的那一筆、cell 正在改的那一格（哪一台、哪一欄、打的字）、
-- local 本機的資料夾（路徑、讀到的每一項、勾了的名稱）、browse 機台上的資料夾（哪一台、哪一個資料夾、讀到哪一步、沒成功的事實、從 UltraVNC 讀到的每一項、勾了的名稱、新增資料夾那一格）、clash 本機已有同名的每一個檔、
-- mode 正在上傳或下載、running 正在跑的每一台、run 正在跑的那一批、last 這一次開著時最後傳完的那一批、lower 下面看哪一個分頁、open 新增機台那一列開著、removing 正在問要不要移除哪一台、add 新增機台那一列打的字
-- 紀錄過完的月份封存成檔：日期範圍涵蓋到時，平台在同一個交易裡把讀到的列交進來（archive.archived('vncscp')），跟還在表裡的接在一起；
-- 機台的狀態、上次傳的那一批照還在資料庫裡的列算：用到的那幾列由 keep 列列出，封存先不帶走，所以不必接封存的列
CREATE VIEW vncscp.vw_vncscp AS
WITH ask AS (
    -- 畫面上的值：沒交的照空的算
    SELECT coalesce(j -> 'picked', '[]'::jsonb) AS picked,
           lower(btrim(coalesce(j ->> 'query', ''))) AS query,
           CASE WHEN jsonb_typeof(j -> 'ids') = 'array' THEN j -> 'ids' END AS ids,
           coalesce(nullif(j ->> 'view', '')::integer, 0) AS view,
           lower(btrim(coalesce(j ->> 'word', ''))) AS word,
           nullif(j ->> 'from', '')::date AS day_from,
           nullif(j ->> 'to', '')::date AS day_to,
           coalesce(nullif(j ->> 'pick', '')::integer, 0) AS pick,
           CASE WHEN jsonb_typeof(j -> 'cell') = 'object' THEN j -> 'cell' ELSE '{}'::jsonb END AS cell,
           CASE WHEN jsonb_typeof(j -> 'local') = 'object' THEN j -> 'local' ELSE '{}'::jsonb END AS local,
           CASE WHEN jsonb_typeof(j -> 'browse') = 'object' THEN j -> 'browse' ELSE '{}'::jsonb END AS browse,
           CASE WHEN jsonb_typeof(j -> 'clash') = 'array' THEN j -> 'clash' ELSE '[]'::jsonb END AS clash,
           coalesce(j ->> 'mode', '') AS mode,
           coalesce(j -> 'running', '[]'::jsonb) AS running,
           nullif(j ->> 'run', '')::uuid AS run,
           nullif(j ->> 'last', '')::uuid AS last,
           coalesce(nullif(j ->> 'lower', ''), 'files') AS lower,
           coalesce((j ->> 'open')::boolean, false) AS open,
           coalesce(nullif(j ->> 'removing', '')::integer, 0) AS removing,
           CASE WHEN jsonb_typeof(j -> 'add') = 'object' THEN j -> 'add' ELSE '{}'::jsonb END AS add
      FROM (SELECT coalesce(nullif(current_setting('vncscp.ask', true), '')::jsonb, '{}'::jsonb) AS j) AS one),
-- 本機的資料夾：最後一次換成的那一個
scan AS (
    SELECT s.id, s.folder FROM vncscp.vncscp AS s WHERE s.type = 'scan' ORDER BY s.id DESC LIMIT 1),
-- 每一台的每一版名稱、IP、Port：登錄時那一版與之後每一次改的，帶著前一版的位址
version AS (
    SELECT coalesce(v.machine_id, v.id) AS machine_id, v.id, v.type, v.name, v.ip, v.port,
           lag(v.ip) OVER w AS was_ip, lag(v.port) OVER w AS was_port
      FROM vncscp.vncscp AS v
     WHERE v.type IN ('machine', 'edit')
    WINDOW w AS (PARTITION BY coalesce(v.machine_id, v.id) ORDER BY v.id)),
-- 每一台現在的名稱、IP、Port（含移除了的，紀錄照樣寫得出是哪一台）；沒有名稱的用 IP:Port 認
machine AS (
    SELECT DISTINCT ON (v.machine_id) v.machine_id AS id, v.name, v.ip, v.port,
           v.ip || ':' || v.port AS address,
           coalesce(v.name, v.ip || ':' || v.port) AS title
      FROM version AS v
     ORDER BY v.machine_id, v.id DESC),
-- 現在的每一台：沒有移除的；遠端路徑是最後一次換的；VNC 密碼設了沒看最後一次換的；位址換了、換了 VNC 密碼之後，之前的連線結果不再算數
station AS (
    SELECT m.id, m.name, m.ip, m.port, m.address, m.title, p.remote_path,
           coalesce(k.outcome = 'set', false) AS secret_on,
           coalesce(p.remote_path, '') <> '' AND vncscp.vncscp_path_fault(p.remote_path) IS NULL AS path_ok,
           greatest((SELECT max(v.id) FROM version AS v WHERE v.machine_id = m.id AND v.type = 'edit' AND (v.ip, v.port) IS DISTINCT FROM (v.was_ip, v.was_port)), k.id) AS reset_id
      FROM machine AS m
      LEFT JOIN LATERAL (
            SELECT p.id, p.remote_path FROM vncscp.vncscp AS p
             WHERE p.type = 'path' AND p.machine_id = m.id ORDER BY p.id DESC LIMIT 1) AS p ON true
      LEFT JOIN LATERAL (
            SELECT k.id, k.outcome FROM vncscp.vncscp AS k
             WHERE k.type = 'secret' AND k.machine_id = m.id ORDER BY k.id DESC LIMIT 1) AS k ON true
     WHERE NOT EXISTS (SELECT 1 FROM vncscp.vncscp AS d WHERE d.type = 'remove' AND d.machine_id = m.id)),
-- 每一次傳送要傳的與試過的每一個檔（含這一次交進來的封存列）
files AS (
    SELECT p.* FROM vncscp.vncscp AS p WHERE p.type IN ('file', 'put', 'get')
    UNION ALL
    SELECT * FROM jsonb_populate_recordset(NULL::vncscp.vncscp, archive.archived('vncscp')) AS a
     WHERE a.type IN ('file', 'put', 'get') AND NOT EXISTS (SELECT 1 FROM vncscp.vncscp AS t WHERE t.id = a.id)),
-- 每一次上傳、下載、連線、指令的結束（含這一次交進來的封存列）
ends AS (
    SELECT h.*, (extract(epoch FROM h.created_at - h.started_at) * 1000)::bigint AS spent_ms
      FROM (SELECT * FROM vncscp.vncscp AS v WHERE v.type IN ('send', 'fetch', 'link', 'term')
            UNION ALL
            SELECT * FROM jsonb_populate_recordset(NULL::vncscp.vncscp, archive.archived('vncscp')) AS a
             WHERE a.type IN ('send', 'fetch', 'link', 'term') AND NOT EXISTS (SELECT 1 FROM vncscp.vncscp AS t WHERE t.id = a.id)) AS h),
-- 那一次傳送的那一台的每一個檔：要傳的（file；上傳是整批共用一份，下載是每台各一份）配上試過的結果（put／get），資料夾不算
-- 排在第幾：建不出 0、機台上沒有與其他沒傳成 1、傳到一半 2、沒傳 3、略過 4、成功 5
sheet AS (
    SELECT e.id AS end_id, f.id, f.relative, f.bytes, p.outcome, p.sent_bytes,
           CASE WHEN p.outcome = 'ok' THEN 5
                WHEN p.outcome = 'skipped' THEN 4
                WHEN p.outcome = 'cannot-create' THEN 0
                WHEN p.outcome IN ('missing', 'aborted', 'cannot-write') THEN 1
                WHEN p.outcome = 'cut' AND coalesce(p.sent_bytes, 0) > 0 THEN 2
                ELSE 3 END AS rank
      FROM ends AS e
      JOIN files AS f ON f.type = 'file' AND f.batch = e.batch AND (f.machine_id IS NULL OR f.machine_id = e.machine_id) AND f.bytes IS NOT NULL
      LEFT JOIN files AS p ON p.type IN ('put', 'get') AND p.batch = e.batch AND p.machine_id = e.machine_id AND p.relative = f.relative
     WHERE e.type IN ('send', 'fetch')),
-- 每一次傳送的那一台：要傳幾個檔、多大（略過的不算）、傳到幾個、建不出幾個、機台上沒有幾個、其他沒傳成幾個、傳到一半幾個、沒傳幾個、略過幾個，各自第一個的檔名
tallied AS (
    SELECT s.end_id,
           count(*) FILTER (WHERE s.rank <> 4)::integer AS file_count,
           coalesce(sum(s.bytes) FILTER (WHERE s.rank <> 4), 0)::bigint AS total_bytes,
           count(*) FILTER (WHERE s.rank = 5)::integer AS got,
           count(*) FILTER (WHERE s.rank = 0)::integer AS bad,
           count(*) FILTER (WHERE s.outcome = 'missing')::integer AS gone,
           count(*) FILTER (WHERE s.outcome IN ('aborted', 'cannot-write'))::integer AS lost,
           count(*) FILTER (WHERE s.rank = 2)::integer AS half,
           count(*) FILTER (WHERE s.rank = 3)::integer AS none,
           count(*) FILTER (WHERE s.rank = 4)::integer AS skipped,
           (array_agg(regexp_replace(s.relative, '^.*\\', '') ORDER BY s.id) FILTER (WHERE s.rank = 0))[1] AS bad_name,
           (array_agg(regexp_replace(s.relative, '^.*\\', '') ORDER BY s.id) FILTER (WHERE s.outcome = 'missing'))[1] AS gone_name,
           (array_agg(regexp_replace(s.relative, '^.*\\', '') ORDER BY s.id) FILTER (WHERE s.outcome IN ('aborted', 'cannot-write')))[1] AS lost_name
      FROM sheet AS s
     GROUP BY s.end_id),
-- 每一次結束：沒成功的那一句、算不算出錯、有沒有登入成功、傳到幾個檔
said AS (
    SELECT e.id, e.type, e.created_at, e.started_at, e.spent_ms, e.connected_ms, e.remote_path, e.local_path, e.command, e.ip || ':' || e.port AS address, e.port,
           e.outcome, e.step, e.detail, e.reply, e.batch, e.machine_id,
           coalesce(t.file_count, 0) AS file_count, coalesce(t.total_bytes, 0) AS total_bytes, coalesce(t.got, 0) AS got, coalesce(t.bad, 0) AS bad, coalesce(t.gone, 0) AS gone,
           coalesce(t.lost, 0) AS lost, coalesce(t.half, 0) AS half, coalesce(t.none, 0) AS none, coalesce(t.skipped, 0) AS skipped,
           vncscp.vncscp_note(e.type, e.outcome, e.step, e.detail, e.ip || ':' || e.port, e.spent_ms, coalesce(t.file_count, 0), coalesce(t.got, 0),
                           CASE e.outcome WHEN 'cannot-create' THEN t.bad WHEN 'missing' THEN t.gone ELSE t.lost END, coalesce(t.half, 0),
                           CASE e.outcome WHEN 'cannot-create' THEN t.bad_name WHEN 'missing' THEN t.gone_name ELSE t.lost_name END) AS note,
           e.outcome <> 'ok' AND NOT (e.outcome IN ('cancelled', 'stopped') AND e.type <> 'term' AND coalesce(t.got, 0) + coalesce(t.half, 0) = 0) AS danger,
           -- 連上了沒：登入成功就算連上；還沒登入就取消的不算連過
           e.connected_ms IS NOT NULL AS linked,
           e.connected_ms IS NULL AND e.outcome IN ('cancelled', 'stopped') AS skipped_link
      FROM ends AS e
      LEFT JOIN tallied AS t ON t.end_id = e.id),
-- 每一台最後一次連線（上傳、下載、連線、指令都算；還沒登入就取消的不算）：位址或 VNC 密碼換了之後的才算
conn AS (
    SELECT DISTINCT ON (r.machine_id) r.id, r.machine_id, r.created_at, r.linked, r.note
      FROM said AS r
      JOIN station AS s ON s.id = r.machine_id
     WHERE r.id > coalesce(s.reset_id, 0) AND NOT r.skipped_link AND EXISTS (SELECT 1 FROM vncscp.vncscp AS t WHERE t.id = r.id)
     ORDER BY r.machine_id, r.id DESC),
-- 每一台最後一次上傳或下載的結果：在最後一次連不上之後的才算（連不上之後就不寫上一次傳了什麼）
moved AS (
    SELECT DISTINCT ON (r.machine_id) r.id, r.machine_id, r.danger,
           CASE WHEN r.outcome = 'ok' THEN CASE r.type WHEN 'send' THEN '上傳 ' ELSE '下載 ' END || r.got || ' 個檔' ELSE r.note END AS text
      FROM said AS r
      JOIN station AS s ON s.id = r.machine_id
     WHERE r.type IN ('send', 'fetch') AND r.id > coalesce(s.reset_id, 0) AND (r.linked OR r.skipped_link)
       AND EXISTS (SELECT 1 FROM vncscp.vncscp AS t WHERE t.id = r.id)
       AND r.id > coalesce((SELECT max(f.id) FROM said AS f WHERE f.machine_id = r.machine_id AND NOT f.linked AND NOT f.skipped_link), 0)
     ORDER BY r.machine_id, r.id DESC),
-- 上次傳的那一批：最後一次按「上傳」或「下載」的那幾台
last_batch AS (
    SELECT r.batch FROM vncscp.vncscp AS r WHERE r.type IN ('send', 'fetch') ORDER BY r.id DESC LIMIT 1),
-- 這一次開著時最後傳完的那一批（ask.last）每一台怎麼結束
tally AS (
    SELECT count(*) FILTER (WHERE r.outcome = 'ok') AS ok,
           count(*) FILTER (WHERE r.outcome NOT IN ('ok', 'cancelled', 'stopped')) AS bad,
           count(*) FILTER (WHERE r.outcome IN ('cancelled', 'stopped')) AS stop,
           coalesce(bool_or(r.outcome = 'stopped'), false) AS stopped,
           min(CASE r.type WHEN 'send' THEN '上傳' ELSE '下載' END) AS word
      FROM said AS r
     WHERE r.type IN ('send', 'fetch') AND r.batch = (SELECT a.last FROM ask AS a)),
-- 那一批每一台沒成功的事實，一台一行（記進日誌）：機台名稱與那一次連的 IP:Port、沒成功的那一句、那一句沒寫到的對象或原文、收到的回覆、結束的代碼與停在哪一步
fails AS (
    SELECT string_agg(coalesce(m.name || ' ', '') || r.address || '：' || coalesce(r.note, r.outcome)
                      || CASE WHEN r.detail IS NOT NULL AND strpos(coalesce(r.note, ''), r.detail) = 0 AND strpos(coalesce(r.reply, ''), r.detail) = 0 THEN ' · ' || r.detail ELSE '' END
                      || CASE WHEN r.reply IS NOT NULL THEN ' · 收到的回覆：' || r.reply ELSE '' END
                      || '（' || r.outcome || coalesce(' ' || r.step, '') || '）', chr(10) ORDER BY r.id) AS lines
      FROM said AS r
      LEFT JOIN machine AS m ON m.id = r.machine_id
     WHERE r.type IN ('send', 'fetch') AND r.batch = (SELECT a.last FROM ask AS a) AND r.outcome <> 'ok'),
-- 正在跑的那一批（ask.run）：開始了幾台（start）、結束的每一台怎麼結束、傳成功的傳了多少、一共要傳多少、幾點開始
run AS (
    SELECT count(*) FILTER (WHERE r.type = 'start') AS started,
           count(*) FILTER (WHERE r.type IN ('send', 'fetch') AND r.outcome = 'ok') AS ok,
           count(*) FILTER (WHERE r.type IN ('send', 'fetch') AND r.outcome NOT IN ('ok', 'cancelled', 'stopped')) AS bad,
           count(*) FILTER (WHERE r.type IN ('send', 'fetch') AND r.outcome IN ('cancelled', 'stopped')) AS stop,
           coalesce(sum(r.sent_bytes) FILTER (WHERE r.type IN ('send', 'fetch') AND r.outcome = 'ok'), 0)::bigint AS done_bytes,
           coalesce(sum(r.bytes) FILTER (WHERE r.type = 'start'), 0)::bigint AS total_bytes,
           min(r.created_at) FILTER (WHERE r.type = 'start') AS at
      FROM vncscp.vncscp AS r
     WHERE r.type IN ('start', 'send', 'fetch') AND r.batch = (SELECT a.run FROM ask AS a)),
-- 現在的樣子還要用、封存先不帶走的結束列：每一台最後一次連線、最後一次傳送，上次傳的那一批的每一台
held_run AS (
    SELECT c.id FROM conn AS c
    UNION
    SELECT m.id FROM moved AS m
    UNION
    SELECT r.id FROM vncscp.vncscp AS r WHERE r.type IN ('send', 'fetch') AND r.batch = (SELECT b.batch FROM last_batch AS b)),
-- 那幾次的開始、要傳的與試過的每一個檔也先留著（狀態寫傳到幾個檔要用）
held AS (
    SELECT h.id FROM held_run AS h
    UNION
    SELECT p.id FROM vncscp.vncscp AS p JOIN vncscp.vncscp AS r ON r.batch = p.batch AND (p.machine_id IS NULL OR p.machine_id = r.machine_id)
     WHERE p.type IN ('start', 'file', 'put', 'get') AND r.id IN (SELECT h.id FROM held_run AS h)),
-- 現在的每一台，與畫面上勾了沒、搜得到沒、在不在上次傳的那一批
board AS (
    SELECT s.*,
           s.id IN (SELECT one::integer FROM ask AS a CROSS JOIN LATERAL jsonb_array_elements_text(a.picked) AS one) AS checked,
           (SELECT a.query FROM ask AS a) = '' OR strpos(lower(coalesce(s.name, '') || chr(10) || s.address || chr(10) || coalesce(s.remote_path, '')), (SELECT a.query FROM ask AS a)) > 0 AS shown,
           s.id IN (SELECT r.machine_id FROM vncscp.vncscp AS r WHERE r.type IN ('send', 'fetch') AND r.batch = (SELECT b.batch FROM last_batch AS b)) AS in_last
      FROM station AS s),
-- 機台表要列的那幾台：給了編號是那幾台（上傳、下載、改一格、移除、看資料夾用，不管搜尋），沒給是搜得到的
listed AS (
    SELECT b.*
      FROM board AS b CROSS JOIN ask AS k
     WHERE (k.ids IS NULL AND b.shown)
        OR (k.ids IS NOT NULL AND b.id IN (SELECT one::integer FROM jsonb_array_elements_text(k.ids) AS one))),
-- 正在跑的那一批是上傳時，每一台上傳前要先建的資料夾：遠端資料夾本身、要傳的每一個資料夾與每一個檔所在的每一層，從淺到深、同一個不分大小寫只建一次（跟 UltraVNC Viewer 一樣，已經有的機台回失敗，不影響）
dirs AS (
    SELECT l.id, coalesce(array_agg(d.dir ORDER BY d.depth, d.first) FILTER (WHERE d.dir IS NOT NULL), ARRAY[]::text[]) AS dirs
      FROM listed AS l
     CROSS JOIN LATERAL (SELECT regexp_replace(coalesce(l.remote_path, ''), '[\\/]+$', '') || '\' AS root) AS r
      LEFT JOIN LATERAL (
            SELECT DISTINCT ON (lower(p.dir)) p.dir, p.depth, p.first
              FROM (SELECT array_to_string(x.parts[1:d.depth], '\') AS dir, d.depth, x.first
                      FROM (SELECT string_to_array(f.full_dir, '\') AS parts, f.first
                              FROM (SELECT rtrim(r.root, '\') AS full_dir, 0::bigint AS first
                                    UNION ALL
                                    SELECT CASE WHEN f.bytes IS NULL THEN r.root || f.relative
                                                WHEN strpos(f.relative, '\') > 0 THEN r.root || regexp_replace(f.relative, '\\[^\\]*$', '')
                                                WHEN r.root ~ '^[A-Za-z]:\\$' THEN r.root
                                                ELSE rtrim(r.root, '\') END,
                                           row_number() OVER (ORDER BY f.id)
                                      FROM vncscp.vncscp AS f
                                     WHERE f.type = 'file' AND f.machine_id IS NULL AND f.batch = (SELECT a.run FROM ask AS a)) AS f
                             WHERE f.full_dir <> '') AS x
                     CROSS JOIN LATERAL generate_series(2, cardinality(x.parts)) AS d(depth)) AS p
             ORDER BY lower(p.dir), p.first, p.depth) AS d ON true
     WHERE (SELECT a.ids FROM ask AS a) IS NOT NULL
     GROUP BY l.id),
-- 紀錄的每一筆：時間、機台、動作、內容、耗時、結果的字
event AS (
    SELECT s.*,
           coalesce(m.title, s.address) AS title,
           regexp_replace(coalesce(s.remote_path, ''), '\\*$', '') || '\' AS folder,
           to_char(s.created_at, 'YYYY-MM-DD HH24:MI:SS') AS at_text,
           CASE s.type WHEN 'send' THEN '上傳' WHEN 'fetch' THEN '下載' WHEN 'link' THEN '連線' ELSE '終端機' END AS action_text,
           CASE s.type WHEN 'send' THEN s.file_count || ' 個檔 · ' || vncscp.vncscp_kb(s.total_bytes) || ' KB → ' || coalesce(s.remote_path, '')
                       WHEN 'fetch' THEN s.file_count || ' 個檔 · ' || vncscp.vncscp_kb(s.total_bytes) || ' KB ← ' || coalesce(s.remote_path, '') || '，存到 ' || coalesce(s.local_path, '')
                       WHEN 'link' THEN s.address
                       ELSE coalesce(s.command, '') END AS what_text,
           to_char(s.spent_ms / 1000.0, 'FM999990.0') || ' 秒' AS took_text,
           coalesce(s.note, '成功') AS note_text
      FROM said AS s
      LEFT JOIN machine AS m ON m.id = s.machine_id),
-- 符合搜尋與日期的：時間、機台、動作、內容、耗時、結果裡有搜尋字（不分大小寫），結束的那一天（照這一庫的時區）在日期範圍裡
found AS (
    SELECT e.*, row_number() OVER (ORDER BY e.created_at DESC, e.id DESC) AS at
      FROM event AS e CROSS JOIN ask AS k
     WHERE strpos(lower(e.at_text || chr(10) || e.title || chr(10) || e.action_text || chr(10) || e.what_text || chr(10) || e.took_text || chr(10) || e.note_text), k.word) > 0
       AND (k.day_from IS NULL OR e.created_at::date >= k.day_from)
       AND (k.day_to IS NULL OR e.created_at::date <= k.day_to)),
-- 右邊選到的那一筆：選過的還在就是它，不然是看得到的最新一筆失敗，都沒有就是最新的那一筆；收到的回覆、可能的原因、每個檔
chosen AS (
    SELECT c.*,
           -- 收到的回覆：照原文，寫是誰回的；UltraVNC 建不出、拒絕登入、列不出、找不到檔時只回一句或一個代碼，沒有說原因
           CASE WHEN c.outcome IN ('ok', 'cancelled', 'stopped', 'no-desktop', 'no-place') THEN '—'
                WHEN c.outcome = 'cannot-create' THEN '建不出檔案'
                WHEN c.outcome = 'password' THEN 'UltraVNC 拒絕登入'
                WHEN c.outcome = 'list' THEN '列不出這個資料夾'
                WHEN c.outcome = 'missing' THEN '找不到檔案'
                ELSE coalesce(nullif(c.reply, ''), '—') END AS reply_text,
           CASE WHEN c.outcome IN ('cannot-create', 'password', 'list', 'missing') THEN 'UltraVNC 只回這一句，沒有說原因'
                WHEN nullif(c.reply, '') IS NULL OR c.outcome IN ('ok', 'cancelled', 'stopped', 'no-desktop', 'no-place') THEN ''
                WHEN c.outcome = 'refused-file' AND c.step = 'session' THEN 'UltraVNC 只回這個代碼（不開放），沒有說原因'
                WHEN c.outcome IN ('unreachable', 'refused', 'closed', 'write-stalled', 'error', 'failed') THEN 'Windows 回報的原文'
                WHEN c.outcome IN ('rejected', 'aborted') THEN 'UltraVNC 給的原因'
                ELSE '' END AS reply_from,
           -- 可能的原因：原因不確定的才列；資料看得出的寫在那一條後面
           CASE WHEN c.outcome = 'cannot-create' THEN ARRAY[
                    '機台上有程式開著同名的檔（例：程式還在跑，dll 換不掉）',
                    'UltraVNC 在機台上用的帳號沒有 ' || c.folder || ' 的寫入權限',
                    '機台上沒有 ' || c.folder]
                WHEN c.outcome IN ('unreachable', 'refused') THEN ARRAY['機台沒開機或網路不通', '機台上的 UltraVNC 沒有在跑',
                    'IP 或 Port 跟機台上 UltraVNC 設定的不一樣（現在填 ' || c.port || '）', '機台的防火牆擋住 ' || c.port]
                WHEN c.outcome = 'closed' THEN ARRAY['網路斷了', 'UltraVNC 被關掉或重新啟動', '機台重新開機']
                WHEN c.outcome = 'password' THEN ARRAY['VNC 密碼跟機台上 UltraVNC 設的不一樣（在機台那一列的 VNC 密碼直接改）', '還沒填 VNC 密碼', '機台上的 UltraVNC 改過密碼']
                WHEN c.outcome = 'list' THEN ARRAY['UltraVNC 在機台上用的帳號沒有讀這個資料夾的權限', '資料夾被刪掉或改名了', '那個磁碟不在了（例：隨身碟拔掉）']
                WHEN c.outcome = 'missing' THEN ARRAY['這一台的 ' || c.folder || ' 裡沒有這個名稱的檔']
                WHEN c.outcome = 'refused-file' AND c.step = 'session' THEN ARRAY['機台的螢幕鎖定中', '機台開機後還沒有人登入 Windows', 'UltraVNC 的設定關掉了檔案傳輸或遠端輸入']
                WHEN c.outcome = 'no-desktop' THEN ARRAY['機台的螢幕鎖定中（UltraVNC 不是以服務執行時）', '「執行」視窗被別的視窗擋住，或 Windows＋R 被停用',
                    '機台上 UltraVNC 的剪貼簿傳輸被關掉', '主螢幕不在最左邊，或游標設成不閃爍']
                ELSE ARRAY[]::text[] END AS causes,
           -- 「機台上沒有 X」是第幾條：旁邊「看機台上的這個資料夾」打開 X（那一台還在清單裡才有）
           CASE WHEN c.outcome = 'cannot-create' THEN c.folder END AS look_path,
           CASE WHEN c.outcome = 'cannot-create' THEN 3 END AS look_at,
           (SELECT st.id FROM station AS st WHERE st.id = c.machine_id) AS live_machine,
           CASE WHEN c.type NOT IN ('send', 'fetch') OR c.file_count + c.skipped = 0 THEN '—'
                ELSE array_to_string(ARRAY['成功 ' || c.got || '/' || c.file_count,
                                           CASE WHEN c.bad > 0 THEN '建不出 ' || c.bad END,
                                           CASE WHEN c.gone > 0 THEN '機台上沒有 ' || c.gone END,
                                           CASE WHEN c.lost > 0 THEN '沒傳成 ' || c.lost END,
                                           CASE WHEN c.half > 0 THEN '傳到一半 ' || c.half END,
                                           CASE WHEN c.none > 0 THEN '沒傳 ' || c.none END,
                                           CASE WHEN c.skipped > 0 THEN '略過 ' || c.skipped END], ' · ') END AS file_sum
      FROM (SELECT f.* FROM found AS f CROSS JOIN ask AS k ORDER BY f.id = k.pick DESC, f.danger DESC, f.at LIMIT 1) AS c),
-- 選到的那一次上傳或下載的每一個檔與它的結果
arrival AS (
    SELECT s.id, s.relative, s.bytes, s.rank,
           CASE WHEN s.rank = 5 THEN '成功'
                WHEN s.rank = 4 THEN '略過，本機已有同名的檔'
                WHEN s.rank = 0 THEN '建不出'
                WHEN s.outcome = 'missing' THEN '機台上沒有'
                WHEN s.outcome = 'aborted' THEN '機台中止'
                WHEN s.outcome = 'cannot-write' THEN '本機寫不進去'
                WHEN s.rank = 2 THEN '傳到一半 · ' || floor(s.sent_bytes * 100.0 / greatest(s.bytes, 1)) || '%'
                ELSE '沒傳' END AS state_text
      FROM chosen AS c
      JOIN sheet AS s ON s.end_id = c.id),
-- 右邊選到的那一筆按複製時的字
told AS (
    SELECT e.id,
           concat_ws(chr(10),
                     '結果：' || e.note_text,
                     '時間：' || e.at_text,
                     '機台：' || e.title || '（' || e.address || '）',
                     '動作：' || e.action_text,
                     '內容：' || e.what_text,
                     '耗時：' || e.took_text,
                     '收到的回覆：' || e.reply_text || CASE WHEN e.reply_from <> '' THEN '（' || e.reply_from || '）' ELSE '' END,
                     '可能的原因：' || CASE WHEN cardinality(e.causes) = 0 THEN '—'
                                           ELSE (SELECT string_agg(chr(10) || c.at || '. ' || c.text, '' ORDER BY c.at) FROM unnest(e.causes) WITH ORDINALITY AS c(text, at)) END,
                     '每個檔：' || e.file_sum || coalesce((SELECT string_agg(chr(10) || a.relative || '　' || a.state_text, '' ORDER BY a.rank, a.relative) FROM arrival AS a), '')) AS text
      FROM chosen AS e),
-- 正在改的那一格（機台那一列的名稱、IP、Port、遠端路徑）：去掉前後空白；哪一台、它現在的值
typed_cell AS (
    SELECT c.*, s.id AS held, s.title, s.name AS was_name, s.ip AS was_ip, s.port AS was_port, coalesce(s.remote_path, '') AS was_path,
           CASE WHEN c.field = 'port' AND c.value ~ '^[0-9]{1,9}$' AND c.value::integer BETWEEN 1 AND 65535 THEN c.value::integer END AS port
      FROM (SELECT coalesce(nullif(a.cell ->> 'id', '')::integer, 0) AS id,
                   coalesce(a.cell ->> 'field', '') AS field,
                   btrim(coalesce(a.cell ->> 'value', '')) AS value
              FROM ask AS a) AS c
      LEFT JOIN station AS s ON s.id = c.id),
-- 那一格存不成的原因，照順序只寫第一條：IP、Port 沒填、Port 不能用、同一個 IP:Port 已經有另一台、遠端路徑的寫法不對
cell_fault AS (
    SELECT c.*,
           CASE WHEN c.held IS NULL THEN NULL
                WHEN c.field = 'path' THEN vncscp.vncscp_path_fault(c.value)
                WHEN c.field = 'ip' AND c.value = '' THEN '先填 IP，例如 192.168.10.23'
                WHEN c.field = 'ip' THEN (SELECT c.value || ':' || c.was_port || ' 已經在清單裡' || coalesce('（' || s.name || '）', '')
                                            FROM station AS s WHERE s.id <> c.id AND s.address = c.value || ':' || c.was_port ORDER BY s.id LIMIT 1)
                WHEN c.field = 'port' AND c.value = '' THEN '先填 Port，機台上 UltraVNC 用的那個，例如 5900'
                WHEN c.field = 'port' AND c.port IS NULL THEN 'Port「' || c.value || '」不能用：要是 1 到 65535 的數字'
                WHEN c.field = 'port' THEN (SELECT c.was_ip || ':' || c.port || ' 已經在清單裡' || coalesce('（' || s.name || '）', '')
                                              FROM station AS s WHERE s.id <> c.id AND s.address = c.was_ip || ':' || c.port ORDER BY s.id LIMIT 1) END AS fault,
           CASE c.field WHEN 'name' THEN coalesce(c.was_name, '') <> c.value
                        WHEN 'ip' THEN c.was_ip <> c.value
                        WHEN 'port' THEN c.was_port::text <> c.value
                        WHEN 'path' THEN c.was_path <> c.value
                        ELSE false END AS changed
      FROM typed_cell AS c),
-- 新增機台那一列打的字：去掉前後空白；Port 要是 1 到 65535 的數字；同一個 IP:Port 不能有兩台
typed_add AS (
    SELECT t.*, CASE WHEN t.port_text ~ '^[0-9]{1,9}$' AND t.port_text::integer BETWEEN 1 AND 65535 THEN t.port_text::integer END AS port
      FROM (SELECT btrim(coalesce(a.add ->> 'name', '')) AS name,
                   btrim(coalesce(a.add ->> 'ip', '')) AS ip,
                   btrim(coalesce(a.add ->> 'port', '')) AS port_text
              FROM ask AS a) AS t),
-- 寫不成的原因，照順序只寫第一條；field 是要把游標放回去的那一格
add_fault AS (
    SELECT c.*,
           CASE WHEN c.ip = '' THEN '先填 IP，例如 192.168.10.23'
                WHEN c.port_text = '' THEN '先填 Port，機台上 UltraVNC 用的那個，例如 5900'
                WHEN c.port IS NULL THEN 'Port「' || c.port_text || '」不能用：要是 1 到 65535 的數字'
                ELSE (SELECT c.ip || ':' || c.port || ' 已經在清單裡' || coalesce('（' || s.name || '）', '')
                        FROM station AS s WHERE s.address = c.ip || ':' || c.port ORDER BY s.id LIMIT 1) END AS fault,
           CASE WHEN c.ip = '' THEN 'ip'
                WHEN c.port_text = '' OR c.port IS NULL THEN 'port'
                WHEN EXISTS (SELECT 1 FROM station AS s WHERE s.address = c.ip || ':' || c.port) THEN 'ip'
                ELSE '' END AS field
      FROM typed_add AS c),
-- 本機的資料夾：讀到的每一項（名稱、是不是資料夾、大小、修改時間）、勾了沒；照名稱排是資料夾在前、再照名稱（數字照大小）
shelf AS (
    SELECT e.value ->> 'name' AS name,
           coalesce((e.value ->> 'dir')::boolean, false) AS dir,
           nullif(e.value ->> 'size', '')::bigint AS size,
           nullif(e.value ->> 'mtime', '')::timestamp with time zone AS mtime,
           coalesce(a.local -> 'on', '[]'::jsonb) ? (e.value ->> 'name') AS picked,
           e.at
      FROM ask AS a
     CROSS JOIN LATERAL jsonb_array_elements(coalesce(a.local -> 'entries', '[]'::jsonb)) WITH ORDINALITY AS e(value, at)),
-- 機台上的資料夾：正在看哪一台、哪一個資料夾、讀到哪一步（connect 連線中、list 讀取中、ready 讀到了、fail 沒成功、busy 那一台正在傳送）、沒成功的事實、讀到的每一項、新增資料夾那一格
peek AS (
    SELECT a.browse AS j,
           nullif(a.browse ->> 'machine', '')::integer AS machine_id,
           coalesce(a.browse ->> 'dir', '') AS dir,
           coalesce(a.browse ->> 'phase', '') AS phase,
           a.browse ->> 'outcome' AS outcome,
           a.browse ->> 'step' AS step,
           a.browse ->> 'detail' AS detail,
           a.browse ->> 'reply' AS reply,
           coalesce(a.browse ->> 'name', '') AS new_name,
           coalesce((a.browse ->> 'tried')::boolean, false) AS tried,
           coalesce(a.browse ->> 'made', '') AS made,
           a.mode,
           jsonb_array_length(a.clash) > 0 AS clashing,
           nullif(a.browse ->> 'machine', '')::integer IN (SELECT one::integer FROM jsonb_array_elements_text(a.running) AS one) AS busy
      FROM ask AS a
     WHERE a.browse ? 'machine'),
entry AS (
    SELECT e.value ->> 'name' AS name,
           coalesce((e.value ->> 'dir')::boolean, false) AS dir,
           coalesce((e.value ->> 'drive')::boolean, false) AS drive,
           nullif(e.value ->> 'size', '')::bigint AS size,
           nullif(e.value ->> 'mtime', '')::timestamp with time zone AS mtime,
           coalesce(b.j -> 'on', '[]'::jsonb) ? (e.value ->> 'name') AS picked,
           e.at
      FROM peek AS b
     CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN b.phase = 'ready' THEN coalesce(b.j -> 'entries', '[]'::jsonb) ELSE '[]'::jsonb END) WITH ORDINALITY AS e(value, at)),
crumb AS (
    SELECT 0::bigint AS at, '磁碟'::text AS text, ''::text AS dir FROM peek
    UNION ALL
    SELECT p.at, CASE WHEN p.at = 1 THEN p.part || '\' ELSE p.part END,
           array_to_string((string_to_array(regexp_replace(b.dir, '\\$', ''), '\'))[1:p.at], '\') || '\'
      FROM peek AS b
     CROSS JOIN LATERAL unnest(string_to_array(regexp_replace(b.dir, '\\$', ''), '\')) WITH ORDINALITY AS p(part, at)
     WHERE b.dir <> ''),
look AS (
    SELECT b.*, m.title, m.address, m.ip, m.port, coalesce(m.remote_path, '') AS remote_path,
           CASE WHEN b.dir = '' THEN NULL ELSE vncscp.vncscp_path_fault(b.dir) END AS here_fault,
           -- 就是那一台現在的遠端路徑：不分大小寫，結尾有沒有 \ 都算
           b.dir <> '' AND lower(regexp_replace(b.dir, '\\+$', '')) = lower(regexp_replace(coalesce(m.remote_path, ''), '\\+$', '')) AS same,
           CASE WHEN b.new_name = '' OR btrim(b.new_name) = '' THEN '先填名稱'
                WHEN b.new_name ~ '[\\/:*?"<>|]' THEN '名稱不能有 \ / : * ? " < > |'
                WHEN EXISTS (SELECT 1 FROM entry AS e WHERE lower(e.name) = lower(btrim(b.new_name))) THEN b.dir || ' 已經有 ' || btrim(b.new_name) END AS name_fault,
           (SELECT count(*) FROM entry)::integer AS entries,
           -- 沒成功的可能原因
           CASE WHEN b.phase <> 'fail' THEN ARRAY[]::text[]
                WHEN b.outcome = 'list' THEN ARRAY['UltraVNC 在機台上用的帳號沒有讀這個資料夾的權限', '資料夾被刪掉或改名了', '那個磁碟不在了（例：隨身碟拔掉）']
                WHEN b.outcome = 'mkdir' THEN ARRAY['UltraVNC 在機台上用的帳號沒有 ' || b.dir || ' 的寫入權限', '機台上已經有同名的檔或資料夾']
                WHEN b.outcome IN ('unreachable', 'refused') THEN ARRAY['機台沒開機或網路不通', '機台上的 UltraVNC 沒有在跑',
                    'IP 或 Port 跟機台上 UltraVNC 設定的不一樣（現在填 ' || m.port || '）', '機台的防火牆擋住 ' || m.port]
                WHEN b.outcome = 'closed' THEN ARRAY['網路斷了', 'UltraVNC 被關掉或重新啟動', '機台重新開機']
                WHEN b.outcome = 'password' THEN ARRAY['VNC 密碼跟機台上 UltraVNC 設的不一樣（在機台那一列的 VNC 密碼直接改）', '還沒填 VNC 密碼', '機台上的 UltraVNC 改過密碼']
                WHEN b.outcome = 'refused-file' AND b.step = 'session' THEN ARRAY['機台的螢幕鎖定中', '機台開機後還沒有人登入 Windows', 'UltraVNC 的設定關掉了檔案傳輸或遠端輸入']
                ELSE ARRAY[]::text[] END AS causes
      FROM peek AS b
      LEFT JOIN station AS m ON m.id = b.machine_id)
SELECT ('machine')::character varying(7) AS type,
       (b.id)::integer AS id,
       (NULL)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (NULL)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (b.checked)::boolean AS picked,
       (b.name)::character varying(50) AS name,
       (b.title)::character varying(51) AS title,
       (b.address)::character varying(51) AS address,
       (b.ip)::character varying(45) AS ip,
       (b.port)::integer AS port,
       (CASE WHEN c.id = b.id AND c.field = 'name' AND c.fault IS NOT NULL THEN c.value ELSE coalesce(b.name, '') END)::text AS name_text,
       (CASE WHEN c.id = b.id AND c.field = 'ip' AND c.fault IS NOT NULL THEN c.value ELSE b.ip END)::text AS ip_text,
       (CASE WHEN c.id = b.id AND c.field = 'port' AND c.fault IS NOT NULL THEN c.value ELSE b.port::text END)::text AS port_text,
       (CASE WHEN c.id = b.id AND c.field = 'path' AND c.fault IS NOT NULL THEN c.value ELSE coalesce(b.remote_path, '') END)::character varying(32767) AS path_text,
       (c.id = b.id AND c.field = 'ip' AND c.fault IS NOT NULL)::boolean AS ip_bad,
       (c.id = b.id AND c.field = 'port' AND c.fault IS NOT NULL)::boolean AS port_bad,
       (c.id = b.id AND c.field = 'path' AND c.fault IS NOT NULL)::boolean AS path_bad,
       (coalesce(b.remote_path, '還沒填遠端路徑'))::character varying(32767) AS path_title,
       (b.secret_on)::boolean AS secret_on,
       (CASE WHEN b.secret_on THEN 'VNC 密碼已設定，畫面上不顯示內容' ELSE '還沒設定 VNC 密碼' END)::text AS secret_title,
       (b.remote_path)::character varying(32767) AS remote_path,
       (CASE WHEN b.path_ok THEN regexp_replace(b.remote_path, '\\+$', '') || '\' ELSE '' END)::character varying(32767) AS start_dir,
       (regexp_replace(coalesce(b.remote_path, ''), '[\\/]+$', '') || '\')::character varying(32767) AS send_root,
       (ds.dirs)::text[] AS send_dirs,
       (regexp_replace(b.title, '[\\/:*?"<>|]', '_', 'g'))::text AS save_name,
       (CASE WHEN n.id IS NULL THEN '—' WHEN NOT n.linked THEN vncscp.vncscp_at(n.created_at) || ' ' || n.note ELSE vncscp.vncscp_at(n.created_at) || ' 連得上' || coalesce('，' || mv.text, '') END)::text AS state_text,
       (CASE WHEN n.id IS NULL THEN '還沒連過' WHEN NOT n.linked THEN vncscp.vncscp_at(n.created_at) || ' ' || n.note ELSE vncscp.vncscp_at(n.created_at) || ' 連得上' || coalesce('，' || mv.text, '') END)::text AS state_title,
       (CASE WHEN n.id IS NOT NULL AND (NOT n.linked OR coalesce(mv.danger, false)) THEN 'Danger' END)::character varying(9) AS state_ink,
       (CASE WHEN n.id IS NULL THEN NULL WHEN n.linked THEN (extract(epoch FROM n.created_at) * 1000)::bigint ELSE 0 END)::bigint AS state_sort,
       (n.id IS NOT NULL AND NOT n.linked)::boolean AS retry_on,
       ('再連一次' || b.title)::text AS retry_title,
       ('取消' || b.title)::text AS stop_title,
       (b.id = k.view)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (b.id)::bigint AS sort
  FROM listed AS b
 CROSS JOIN ask AS k
 CROSS JOIN cell_fault AS c
  LEFT JOIN dirs AS ds ON ds.id = b.id
  LEFT JOIN conn AS n ON n.machine_id = b.id
  LEFT JOIN moved AS mv ON mv.machine_id = b.id
UNION ALL
SELECT ('local')::character varying(7) AS type,
       (e.at::integer)::integer AS id,
       (e.name)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (NULL)::character varying(32767) AS here,
       (e.dir)::boolean AS is_dir,
       (CASE WHEN e.dir THEN '資料夾' ELSE vncscp.vncscp_kb(e.size) || ' KB' END)::character varying(24) AS size_text,
       (CASE WHEN e.dir THEN -1 ELSE e.size END)::bigint AS size_sort,
       (CASE WHEN e.dir THEN 'TextMuted' END)::character varying(9) AS size_ink,
       (vncscp.vncscp_when(e.mtime))::character varying(16) AS mtime_text,
       (e.mtime)::timestamp with time zone AS mtime_sort,
       (row_number() OVER (ORDER BY NOT e.dir, e.name COLLATE vncscp.vncscp_name, e.at))::bigint AS name_sort,
       (e.picked)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (row_number() OVER (ORDER BY NOT e.dir, e.name COLLATE vncscp.vncscp_name, e.at))::bigint AS sort
  FROM shelf AS e
UNION ALL
SELECT ('event')::character varying(7) AS type,
       (e.id)::integer AS id,
       (NULL)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (NULL)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (NULL)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (e.at_text)::character varying(19) AS at_text,
       (e.created_at)::timestamp with time zone AS at_sort,
       (e.title)::character varying(51) AS machine_title,
       (e.action_text)::character varying(4) AS action_text,
       (e.what_text)::text AS what_text,
       (e.took_text)::character varying(16) AS took_text,
       (e.spent_ms)::bigint AS took_sort,
       (e.note_text)::text AS note_text,
       (CASE WHEN e.danger THEN 'Danger' END)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (e.at)::bigint AS sort
  FROM found AS e
UNION ALL
SELECT ('pick')::character varying(7) AS type,
       (e.id)::integer AS id,
       (NULL)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (NULL)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (NULL)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (e.at_text)::character varying(19) AS at_text,
       (e.created_at)::timestamp with time zone AS at_sort,
       (e.title)::character varying(51) AS machine_title,
       (e.action_text)::character varying(4) AS action_text,
       (e.what_text)::text AS what_text,
       (e.took_text)::character varying(16) AS took_text,
       (e.spent_ms)::bigint AS took_sort,
       (e.note_text)::text AS note_text,
       (CASE WHEN e.danger THEN 'Danger' END)::character varying(6) AS note_ink,
       (CASE WHEN e.danger THEN 'Danger' WHEN e.note IS NOT NULL THEN 'TextMuted' END)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (e.title || '（' || e.address || '）')::text AS machine_text,
       (e.reply_text)::text AS reply_text,
       (e.reply_from)::text AS reply_from,
       (e.reply_from <> '')::boolean AS from_on,
       (cardinality(e.causes) = 0)::boolean AS no_causes,
       (e.file_sum)::text AS file_sum,
       (c.text)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (0)::bigint AS sort
  FROM chosen AS e
  LEFT JOIN told AS c ON c.id = e.id
UNION ALL
SELECT ('cause')::character varying(7) AS type,
       (c.at::integer)::integer AS id,
       (NULL)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (NULL)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (NULL)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (e.title)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (e.live_machine)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (c.text)::text AS cause_text,
       (CASE WHEN c.at = e.look_at THEN e.look_path END)::text AS look_path,
       (c.at = e.look_at AND e.live_machine IS NOT NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (c.at)::bigint AS sort
  FROM chosen AS e
 CROSS JOIN LATERAL unnest(e.causes) WITH ORDINALITY AS c(text, at)
UNION ALL
SELECT ('arrival')::character varying(7) AS type,
       (a.id)::integer AS id,
       (NULL)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (NULL)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (vncscp.vncscp_kb(a.bytes) || ' KB')::character varying(24) AS size_text,
       (a.bytes)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (NULL)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (a.state_text)::text AS state_text,
       (NULL)::text AS state_title,
       (CASE WHEN a.rank IN (0, 1, 2) THEN 'Danger' WHEN a.rank IN (3, 4) THEN 'TextMuted' END)::character varying(9) AS state_ink,
       (a.rank)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (a.relative)::character varying(32767) AS file_name,
       (vncscp.vncscp_mid(a.relative, 60))::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (row_number() OVER (ORDER BY a.rank, a.relative COLLATE "zh-Hant-TW-x-icu", a.id))::bigint AS sort
  FROM arrival AS a
UNION ALL
SELECT ('clash')::character varying(7) AS type,
       (c.at::integer)::integer AS id,
       (c.text)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (NULL)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (NULL)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (c.at)::bigint AS sort
  FROM ask AS k
 CROSS JOIN LATERAL jsonb_array_elements_text(k.clash) WITH ORDINALITY AS c(text, at)
UNION ALL
SELECT ('summary')::character varying(7) AS type,
       (NULL)::integer AS id,
       (NULL)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (NULL)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (NULL)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (a.machine_count)::integer AS machine_count,
       (a.machine_count > 0)::boolean AS has_machines,
       (a.machine_count = 0)::boolean AS no_machines,
       (a.checked_count)::integer AS checked_count,
       (a.hidden_count)::integer AS hidden_count,
       (a.hidden_count > 0)::boolean AS hidden_on,
       (a.last_count)::integer AS last_count,
       (a.last_title)::text AS last_title,
       (a.last_ids)::integer[] AS last_ids,
       (a.last_count > 0)::boolean AS has_last,
       (k.mode = '' AND y.why_up = '')::boolean AS can_up,
       (k.mode = '' AND y.why_down = '')::boolean AS can_down,
       (y.why_up)::text AS why_up,
       (y.why_down)::text AS why_down,
       (CASE WHEN k.mode = 'up' THEN p.local_on || ' 項上傳到勾選的 ' || a.checked_count || ' 台'
                    WHEN k.mode = 'down' AND a.checked_count > 1 THEN '從勾選的 ' || a.checked_count || ' 台下載 ' || p.remote_on || ' 項，每台存進以機台名稱命名的資料夾'
                    WHEN k.mode = 'down' THEN '從勾選的 1 台下載 ' || p.remote_on || ' 項'
                    WHEN p.clashing THEN '本機已有同名的檔，選蓋掉或略過'
                    WHEN a.machine_count = 0 THEN '還沒有機台'
                    WHEN a.checked_count = 0 THEN '先在上面勾機台'
                    WHEN p.local_on > 0 AND a.no_path = 1 THEN a.no_path_title || ' 還沒填遠端路徑'
                    WHEN p.local_on > 0 AND a.no_path > 1 THEN a.no_path_title || ' 等 ' || a.no_path || ' 台還沒填遠端路徑'
                    WHEN p.local_on > 0 AND p.remote_on > 0 THEN '已勾選 ' || a.checked_count || ' 台，左邊 ' || p.local_on || ' 項、右邊 ' || p.remote_on || ' 項'
                    WHEN p.local_on > 0 THEN p.local_on || ' 項上傳到勾選的 ' || a.checked_count || ' 台'
                    WHEN p.remote_on > 0 AND a.checked_count > 1 THEN '從勾選的 ' || a.checked_count || ' 台下載 ' || p.remote_on || ' 項，每台存進以機台名稱命名的資料夾'
                    WHEN p.remote_on > 0 THEN '從勾選的 1 台下載 ' || p.remote_on || ' 項'
                    ELSE '勾左邊的項目上傳，勾右邊的項目下載' END)::text AS mid_note,
       (CASE WHEN k.lower = 'term' THEN '執行時機台螢幕上會跳出命令列視窗'
                    WHEN k.lower = 'log' THEN ''
                    WHEN k.last IS NOT NULL AND NOT t.stopped AND w.parts <> '' THEN t.word || '完：' || w.parts
                    ELSE '上傳到每台機台各自的遠端路徑；下載存到本機的資料夾' END)::text AS tab_note,
       (CASE WHEN k.lower = 'files' AND k.last IS NOT NULL AND NOT t.stopped AND t.bad > 0 THEN 'Danger' ELSE 'TextMuted' END)::character varying(9) AS tab_ink,
       (a.checked_count > 1)::boolean AS down_many,
       (CASE WHEN k.mode <> '' THEN '傳送中，完成或取消後才能改' END)::text AS lock_text,
       (CASE WHEN k.run IS NOT NULL THEN '完成 ' || r.ok || '/' || r.started || ' 台'
                    || CASE WHEN r.bad > 0 THEN ' · 失敗 ' || r.bad || ' 台' ELSE '' END
                    || CASE WHEN r.stop > 0 THEN ' · 取消 ' || r.stop || ' 台' ELSE '' END END)::text AS run_text,
       (r.done_bytes)::bigint AS run_done,
       (vncscp.vncscp_kb(r.total_bytes))::text AS run_total_kb,
       (vncscp.vncscp_at(r.at) || CASE k.mode WHEN 'down' THEN ' 下載' ELSE ' 上傳' END)::text AS run_at,
       (t.bad = 0 AND t.stop = 0)::boolean AS batch_ok,
       (w.parts)::text AS batch_text,
       (w.parts || coalesce(chr(10) || f.lines, ''))::text AS batch_log,
       (c.fault)::text AS cell_fault,
       (CASE WHEN c.fault IS NOT NULL THEN c.title || '的' || CASE c.field WHEN 'name' THEN '名稱' WHEN 'ip' THEN ' IP ' WHEN 'port' THEN ' Port ' ELSE '遠端路徑' END || '沒存：' || c.fault END)::text AS cell_note,
       (nullif(c.value, ''))::character varying(32767) AS cell_value,
       (c.port)::integer AS cell_port,
       (c.held IS NOT NULL AND c.changed)::boolean AS cell_changed,
       ((SELECT count(*) FROM found))::integer AS log_count,
       (CASE WHEN (SELECT count(*) FROM ends) = 0 THEN '還沒有紀錄' ELSE '沒有符合的紀錄' END)::text AS none_text,
       (NOT k.open AND a.machine_count > 0)::boolean AS add_closed,
       (NOT k.open AND a.machine_count = 0)::boolean AS first_use,
       (x.fault)::text AS add_fault,
       (x.field)::character varying(4) AS add_field,
       (nullif(x.name, ''))::character varying(50) AS add_name,
       (x.ip)::character varying(45) AS add_ip,
       (x.port)::integer AS add_port,
       ('已加入並勾選 ' || CASE WHEN x.name <> '' THEN x.name || '（' || x.ip || ':' || x.port || '）' ELSE x.ip || ':' || x.port END)::text AS add_done,
       ((SELECT '移除 ' || s.title || '？這台的 VNC 密碼一起刪掉，紀錄留著' FROM station AS s WHERE s.id = k.removing))::text AS remove_text,
       ((SELECT s.folder FROM scan AS s))::character varying(32767) AS scan_folder,
       (coalesce(nullif(k.local ->> 'folder', ''), '—'))::character varying(32767) AS folder_text,
       (coalesce(k.local ->> 'folder', '') <> '')::boolean AS folder_on,
       (CASE WHEN coalesce(k.local ->> 'folder', '') = '' THEN '按「瀏覽…」選本機的資料夾' WHEN coalesce((k.local ->> 'gone')::boolean, false) THEN '找不到這個資料夾' ELSE '這個資料夾是空的' END)::text AS local_none,
       (p.clashing)::boolean AS clash_on,
       ('本機已有同名的 ' || jsonb_array_length(k.clash) || ' 個檔，沒有蓋掉')::text AS clash_title,
       (CASE WHEN a.machine_count = 0 THEN '還沒有機台' ELSE '點上面一台機台，看它上面的資料夾' END)::text AS remote_none,
       (CASE WHEN a.machine_count = 0 THEN '還沒有機台' ELSE '點上面一台機台，開啟它的命令提示字元' END)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (0)::bigint AS sort
  FROM (SELECT count(*)::integer AS machine_count,
               count(*) FILTER (WHERE b.checked)::integer AS checked_count,
               count(*) FILTER (WHERE b.checked AND NOT b.shown)::integer AS hidden_count,
               count(*) FILTER (WHERE b.checked AND NOT b.path_ok)::integer AS no_path,
               (array_agg(b.title ORDER BY b.id) FILTER (WHERE b.checked AND NOT b.path_ok))[1] AS no_path_title,
               count(*) FILTER (WHERE b.in_last)::integer AS last_count,
               string_agg(b.title, '、' ORDER BY b.id) FILTER (WHERE b.in_last) AS last_title,
               coalesce(array_agg(b.id ORDER BY b.id) FILTER (WHERE b.in_last), '{}') AS last_ids
          FROM board AS b) AS a
 CROSS JOIN tally AS t
 CROSS JOIN fails AS f
 CROSS JOIN run AS r
 CROSS JOIN ask AS k
 CROSS JOIN cell_fault AS c
 CROSS JOIN add_fault AS x
 CROSS JOIN LATERAL (
        SELECT (SELECT count(*) FROM shelf AS s WHERE s.picked)::integer AS local_on,
               (SELECT count(*) FROM entry AS e WHERE e.picked AND NOT e.drive)::integer AS remote_on,
               coalesce((SELECT b.phase = 'ready' AND b.dir <> '' FROM peek AS b), false) AS ready,
               jsonb_array_length(k.clash) > 0 AS clashing) AS p
 CROSS JOIN LATERAL (
        SELECT array_to_string(ARRAY[
                   CASE WHEN t.ok > 0 THEN t.ok || ' 台成功' END,
                   CASE WHEN t.bad > 0 THEN t.bad || ' 台失敗' END,
                   CASE WHEN t.stop > 0 THEN t.stop || ' 台取消' END], '、') AS parts) AS w
 CROSS JOIN LATERAL (
        SELECT CASE WHEN p.clashing THEN '本機已有同名的檔，選蓋掉或略過'
                    WHEN p.local_on = 0 THEN '還沒勾左邊的項目'
                    WHEN a.machine_count = 0 THEN '還沒有機台'
                    WHEN a.checked_count = 0 THEN '還沒勾機台'
                    WHEN a.no_path = 1 THEN a.no_path_title || ' 還沒填遠端路徑'
                    WHEN a.no_path > 1 THEN a.no_path_title || ' 等 ' || a.no_path || ' 台還沒填遠端路徑'
                    ELSE '' END AS why_up,
               CASE WHEN p.clashing THEN '本機已有同名的檔，選蓋掉或略過'
                    WHEN NOT p.ready THEN '還沒列出機台上的資料夾'
                    WHEN p.remote_on = 0 THEN '還沒勾右邊的項目'
                    WHEN a.checked_count = 0 THEN '還沒勾機台'
                    WHEN coalesce(k.local ->> 'folder', '') = '' OR coalesce((k.local ->> 'gone')::boolean, false) THEN '還沒選本機的資料夾'
                    ELSE '' END AS why_down) AS y
UNION ALL
SELECT ('browse')::character varying(7) AS type,
       (b.machine_id)::integer AS id,
       (NULL)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (b.dir)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (NULL)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (coalesce(b.title, '—'))::character varying(51) AS title,
       (coalesce(b.address, ''))::character varying(51) AS address,
       (b.ip)::character varying(45) AS ip,
       (b.port)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (b.remote_path)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (CASE WHEN b.phase <> 'fail' THEN ''
                    WHEN b.outcome = 'list' THEN '列不出這個資料夾'
                    WHEN b.outcome = 'password' THEN 'UltraVNC 拒絕登入'
                    WHEN b.outcome = 'mkdir' THEN 'CommandReturn -1（建不出）' || coalesce('：' || nullif(b.reply, ''), '')
                    ELSE coalesce(nullif(b.reply, ''), '—') END)::text AS reply_text,
       (CASE WHEN b.phase <> 'fail' THEN ''
                    WHEN b.outcome IN ('list', 'password') THEN 'UltraVNC 只回這一句，沒有說原因'
                    WHEN b.outcome = 'mkdir' OR (b.outcome = 'refused-file' AND b.step = 'session') THEN 'UltraVNC 只回這個代碼，沒有說原因'
                    WHEN nullif(b.reply, '') IS NULL THEN ''
                    WHEN b.outcome IN ('unreachable', 'refused', 'closed', 'write-stalled', 'error') THEN 'Windows 回報的原文'
                    ELSE 'UltraVNC 給的原因' END)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       ('命令提示字元 － ' || coalesce(b.title, '') || '（' || coalesce(b.ip, '') || '）')::text AS term_title,
       (CASE WHEN b.phase = 'busy' THEN '傳送中，完成後列出'
                    WHEN b.phase = 'connect' THEN '正在連線 ' || coalesce(b.address, '')
                    WHEN b.phase = 'list' THEN '正在讀取 ' || coalesce(nullif(b.dir, ''), '磁碟清單')
                    WHEN b.phase = 'ready' AND b.entries = 0 THEN '這個資料夾是空的'
                    ELSE '—' END)::text AS browse_none,
       (CASE WHEN b.phase = 'ready' AND b.here_fault IS NOT NULL THEN b.dir || ' 不能當遠端路徑：' || b.here_fault || '；遠端路徑還是 ' || coalesce(nullif(b.remote_path, ''), '—') ELSE '' END)::text AS browse_note,
       (b.phase = 'ready' AND b.here_fault IS NOT NULL)::boolean AS note_on,
       (b.phase = 'fail')::boolean AS fault_on,
       (coalesce(CASE WHEN b.phase <> 'fail' THEN NULL
                    WHEN b.outcome = 'list' THEN '列不出 ' || coalesce(nullif(b.dir, ''), '磁碟清單')
                    WHEN b.outcome = 'mkdir' THEN '建不出 ' || b.dir || b.made
                    WHEN b.outcome IN ('unreachable', 'refused') THEN '連不上 ' || coalesce(b.address, '')
                    WHEN b.outcome = 'password' THEN 'UltraVNC 拒絕登入 ' || coalesce(b.address, '')
                    ELSE vncscp.vncscp_note('link', b.outcome, b.step, b.detail, b.address, 0, 0, 0, 0, 0, NULL) END, ''))::text AS fault_title,
       (b.name_fault)::text AS name_fault,
       (CASE WHEN b.tried AND b.name_fault IS NOT NULL THEN b.name_fault ELSE '建在 ' || b.dir || '；名稱不能有 \ / : * ? " < > |' END)::text AS name_line,
       (b.tried AND b.name_fault IS NOT NULL)::boolean AS name_bad,
       (b.phase = 'ready' AND b.dir <> '' AND NOT b.busy AND b.mode = '' AND NOT b.clashing)::boolean AS can_new,
       (b.phase = 'ready' AND b.dir = '')::boolean AS drives,
       (b.phase = 'ready')::boolean AS ready,
       (CASE WHEN b.phase = 'ready' AND b.dir <> '' AND b.here_fault IS NULL AND NOT b.same THEN b.dir END)::character varying(32767) AS follow_path,
       (coalesce(b.title, '') || '（' || coalesce(b.address, '') || '）' || b.dir || b.made || '：' || concat_ws(' · ', b.outcome, b.step, b.detail, b.reply))::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (0)::bigint AS sort
  FROM look AS b
UNION ALL
SELECT ('reason')::character varying(7) AS type,
       (c.at::integer)::integer AS id,
       (NULL)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (NULL)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (NULL)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (c.text)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (c.at)::bigint AS sort
  FROM look AS b
 CROSS JOIN LATERAL unnest(b.causes) WITH ORDINALITY AS c(text, at)
UNION ALL
SELECT ('crumb')::character varying(7) AS type,
       (c.at::integer)::integer AS id,
       (c.text)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (c.dir)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (NULL)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (c.dir <> b.dir)::boolean AS away,
       (c.at > 0)::boolean AS mono,
       (c.dir = b.dir)::boolean AS same_path,
       (c.at)::bigint AS sort
  FROM crumb AS c CROSS JOIN peek AS b
UNION ALL
SELECT ('entry')::character varying(7) AS type,
       (e.at::integer)::integer AS id,
       (e.name)::text AS entry_name,
       (CASE WHEN e.dir OR e.drive THEN '打開' || e.name ELSE e.name END)::text AS entry_tip,
       (CASE WHEN e.drive THEN e.name WHEN e.dir THEN b.dir || e.name || '\' END)::character varying(32767) AS here,
       (e.dir OR e.drive)::boolean AS is_dir,
       (CASE WHEN e.drive THEN '磁碟' WHEN e.dir THEN '資料夾' ELSE vncscp.vncscp_kb(e.size) || ' KB' END)::character varying(24) AS size_text,
       (CASE WHEN e.drive THEN -2 WHEN e.dir THEN -1 ELSE e.size END)::bigint AS size_sort,
       (CASE WHEN e.dir OR e.drive THEN 'TextMuted' END)::character varying(9) AS size_ink,
       (CASE WHEN e.mtime IS NOT NULL THEN vncscp.vncscp_when(e.mtime) END)::character varying(16) AS mtime_text,
       (e.mtime)::timestamp with time zone AS mtime_sort,
       (row_number() OVER (ORDER BY NOT (e.dir OR e.drive), e.name COLLATE vncscp.vncscp_name, e.at))::bigint AS name_sort,
       (e.picked AND NOT e.drive)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (row_number() OVER (ORDER BY NOT (e.dir OR e.drive), e.name COLLATE vncscp.vncscp_name, e.at))::bigint AS sort
  FROM entry AS e CROSS JOIN peek AS b
UNION ALL
SELECT ('keep')::character varying(7) AS type,
       (h.id)::integer AS id,
       (NULL)::text AS entry_name,
       (NULL)::text AS entry_tip,
       (NULL)::character varying(32767) AS here,
       (NULL)::boolean AS is_dir,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(9) AS size_ink,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::bigint AS name_sort,
       (NULL)::boolean AS picked,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::text AS name_text,
       (NULL)::text AS ip_text,
       (NULL)::text AS port_text,
       (NULL)::character varying(32767) AS path_text,
       (NULL)::boolean AS ip_bad,
       (NULL)::boolean AS port_bad,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS secret_on,
       (NULL)::text AS secret_title,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::text AS save_name,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS retry_on,
       (NULL)::text AS retry_title,
       (NULL)::text AS stop_title,
       (NULL)::boolean AS viewed,
       (NULL)::character varying(19) AS at_text,
       (NULL)::timestamp with time zone AS at_sort,
       (NULL)::character varying(51) AS machine_title,
       (NULL)::character varying(4) AS action_text,
       (NULL)::text AS what_text,
       (NULL)::character varying(16) AS took_text,
       (NULL)::bigint AS took_sort,
       (NULL)::text AS note_text,
       (NULL)::character varying(6) AS note_ink,
       (NULL)::character varying(9) AS result_ink,
       (NULL)::integer AS machine_id,
       (NULL)::text AS machine_text,
       (NULL)::text AS reply_text,
       (NULL)::text AS reply_from,
       (NULL)::boolean AS from_on,
       (NULL)::boolean AS no_causes,
       (NULL)::text AS file_sum,
       (NULL)::text AS event_copy,
       (NULL)::text AS cause_text,
       (NULL)::text AS look_path,
       (NULL)::boolean AS look_on,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::boolean AS can_up,
       (NULL)::boolean AS can_down,
       (NULL)::text AS why_up,
       (NULL)::text AS why_down,
       (NULL)::text AS mid_note,
       (NULL)::text AS tab_note,
       (NULL)::character varying(9) AS tab_ink,
       (NULL)::boolean AS down_many,
       (NULL)::text AS lock_text,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_text,
       (NULL)::text AS batch_log,
       (NULL)::text AS cell_fault,
       (NULL)::text AS cell_note,
       (NULL)::character varying(32767) AS cell_value,
       (NULL)::integer AS cell_port,
       (NULL)::boolean AS cell_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS remove_text,
       (NULL)::character varying(32767) AS scan_folder,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::boolean AS folder_on,
       (NULL)::text AS local_none,
       (NULL)::boolean AS clash_on,
       (NULL)::text AS clash_title,
       (NULL)::text AS remote_none,
       (NULL)::text AS term_title,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS note_on,
       (NULL)::boolean AS fault_on,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::boolean AS can_new,
       (NULL)::boolean AS drives,
       (NULL)::boolean AS ready,
       (NULL)::character varying(32767) AS follow_path,
       (NULL)::text AS browse_log,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::boolean AS same_path,
       (h.id)::bigint AS sort
  FROM held AS h
 ORDER BY type, sort;

-- 照呼叫的帳號（helix_app）看 vncscp 的列級安全：PostgreSQL 15 起才有 security_invoker，init.sql 照版本設 :invoker
\if :invoker
ALTER VIEW vncscp.vw_vncscp SET (security_invoker = true);
\endif

COMMENT ON VIEW vncscp.vw_vncscp IS 'VNCSCP 主畫面：一種列一個 type（machine、local、event、pick、cause、arrival、clash、summary、browse、reason、crumb、entry、keep），畫面上的值由 Store 在同一個交易裡以 set_config(''vncscp.ask'', JSON, true) 交進來；每一格的字、照每一欄排用的值、能不能按、篩選與計數都在這裡算好，先後照 type、sort';

COMMENT ON COLUMN vncscp.vw_vncscp.type IS 'machine＝一台機台；local＝本機資料夾裡的一項；event＝一次上傳、下載、連線或一行指令；pick＝右邊選到的那一筆；cause＝它的一條可能原因；arrival＝它是上傳或下載時的一個檔；clash＝下載時本機已有同名的一個檔；summary＝總數、勾選、上傳與下載能不能按、上次傳的那一批、正在傳的那一批、正在改的那一格、新增機台那一列（一列）；browse＝點選的那一台機台上正在看的資料夾（一列）；reason＝它沒成功的一條可能原因；crumb＝位置的一段；entry＝那個資料夾裡的一項；keep＝封存先不帶走的一列';

COMMENT ON COLUMN vncscp.vw_vncscp.id IS '[machine][browse] 機台的編號；[local][entry][crumb][clash] 第幾項、第幾段；[event][pick] send／fetch／link／term 那一列的流水號；[cause][reason] 第幾條（從 1 起算）；[arrival] file 那一列的流水號；[keep] 先留在資料庫的那一列的流水號';

COMMENT ON COLUMN vncscp.vw_vncscp.entry_name IS '[local][entry] 名稱；[crumb] 那一段寫的字（第一段是「磁碟」）；[clash] 本機已有同名的那一個檔（好幾台時前面帶機台名稱的資料夾）';

COMMENT ON COLUMN vncscp.vw_vncscp.entry_tip IS '[entry] 名稱那一格滑過看到的字：磁碟、資料夾是打開＋名稱，檔案是名稱';

COMMENT ON COLUMN vncscp.vw_vncscp.here IS '[browse] 正在看的資料夾，以 \ 結尾，磁碟清單是空字串；[crumb] 按這一段到哪裡；[entry] 按名稱進到哪裡（磁碟、資料夾），檔案是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.is_dir IS '[local][entry] 是資料夾（磁碟也算）';

COMMENT ON COLUMN vncscp.vw_vncscp.size_text IS '[local][entry][arrival] 大小：一律寫 KB（一位小數、千分位）；資料夾寫「資料夾」、磁碟寫「磁碟」';

COMMENT ON COLUMN vncscp.vw_vncscp.size_sort IS '[local][entry][arrival] 照大小排用的值：位元組；資料夾 -1、磁碟 -2';

COMMENT ON COLUMN vncscp.vw_vncscp.size_ink IS '[local][entry] 大小那一格的字色（平台的顏色名稱）：資料夾、磁碟是 TextMuted，檔案是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.mtime_text IS '[local][entry] 修改時間，寫法同 vncscp.vncscp_when；磁碟是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.mtime_sort IS '[local][entry] 照修改時間排用的值';

COMMENT ON COLUMN vncscp.vw_vncscp.name_sort IS '[local][entry] 照名稱排用的值：資料夾（磁碟）在前，再照名稱（名稱裡的數字照大小）';

COMMENT ON COLUMN vncscp.vw_vncscp.picked IS '[machine] 勾了沒（ask.picked）；[local][entry] 勾了沒（ask.local.on、ask.browse.on），磁碟不能勾';

COMMENT ON COLUMN vncscp.vw_vncscp.name IS '[machine] 機台名稱，最後一次改的；沒填是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.title IS '[machine][browse] 認這一台的字：名稱，沒填寫 IP:Port；[browse] 那一台不在清單裡是破折號；[cause] 那一筆的機台（看機台上的這個資料夾記進日誌用）';

COMMENT ON COLUMN vncscp.vw_vncscp.address IS '[machine][browse] IP:Port；[browse] 那一台不在清單裡是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.ip IS '[machine][browse] IP：連線用';

COMMENT ON COLUMN vncscp.vw_vncscp.port IS '[machine][browse] UltraVNC 的 Port：連線用';

COMMENT ON COLUMN vncscp.vw_vncscp.name_text IS '[machine] 名稱那一格的字；沒填是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.ip_text IS '[machine] IP 那一格的字：剛被擋下（ask.cell）是打的那一個，不然是現在的';

COMMENT ON COLUMN vncscp.vw_vncscp.port_text IS '[machine] Port 那一格的字：剛被擋下是打的那一個，不然是現在的';

COMMENT ON COLUMN vncscp.vw_vncscp.path_text IS '[machine] 遠端路徑那一格的字：剛被擋下是打的那一個，不然是現在的，沒填是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.ip_bad IS '[machine] 這一台的 IP 剛被擋下：格子留著打的字、框線轉紅';

COMMENT ON COLUMN vncscp.vw_vncscp.port_bad IS '[machine] 這一台的 Port 剛被擋下：格子留著打的字、框線轉紅';

COMMENT ON COLUMN vncscp.vw_vncscp.path_bad IS '[machine] 這一台的遠端路徑剛被擋下：格子留著打的字、框線轉紅';

COMMENT ON COLUMN vncscp.vw_vncscp.path_title IS '[machine] 遠端路徑那一格滑過看到的字；沒填寫還沒填遠端路徑';

COMMENT ON COLUMN vncscp.vw_vncscp.secret_on IS '[machine] 這一台設了 VNC 密碼（最後一列 secret 是 set）：格子裡寫圓點，內容不在資料庫';

COMMENT ON COLUMN vncscp.vw_vncscp.secret_title IS '[machine] VNC 密碼那一格滑過看到的字：已設定（畫面上不顯示內容），或還沒設定';

COMMENT ON COLUMN vncscp.vw_vncscp.remote_path IS '[machine][browse] 現在的遠端路徑；沒填是空值（browse 是空字串）';

COMMENT ON COLUMN vncscp.vw_vncscp.start_dir IS '[machine] 點這一台時從哪一個資料夾開始看：遠端路徑填了而且寫法對就是它（以 \ 結尾），不然是空字串（磁碟清單）';

COMMENT ON COLUMN vncscp.vw_vncscp.send_root IS '[machine] 上傳到哪一個資料夾：遠端路徑去掉結尾的 \ 或 / 再補一個 \';

COMMENT ON COLUMN vncscp.vw_vncscp.send_dirs IS '[machine] 給了編號（ask.ids）而且正在跑的那一批（ask.run）是上傳時：上傳前要先在這台建的每一個資料夾，從淺到深；其他時候是空值或空的';

COMMENT ON COLUMN vncscp.vw_vncscp.save_name IS '[machine] 一次從好幾台下載時這一台存進的資料夾名稱：認這一台的字，不能當資料夾名稱的字（\ / : * ? " < > |）換成 _';

COMMENT ON COLUMN vncscp.vw_vncscp.state_text IS '[machine] 狀態：上一次連線的時刻（今天的寫時:分）與結果：連得上（後面接最後一次上傳或下載的結果），或連不上的那一句；還沒連過是破折號；[arrival] 那個檔的結果：成功、建不出、機台上沒有、機台中止、本機寫不進去、傳到一半 · N%、沒傳、略過，本機已有同名的檔';

COMMENT ON COLUMN vncscp.vw_vncscp.state_title IS '[machine] 狀態那一格滑過看到的字；還沒連過寫還沒連過';

COMMENT ON COLUMN vncscp.vw_vncscp.state_ink IS '[machine] 狀態的字色（平台的顏色名稱）：連不上、最後一次傳送出錯是 Danger，其他是空值；[arrival] 建不出、機台上沒有、傳到一半是 Danger，沒傳、略過是 TextMuted，成功是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.state_sort IS '[machine] 照狀態排用的值：連得上是那一刻（毫秒），連不上是 0，還沒連過是空值；[arrival] 有問題的在前：建不出 0、機台上沒有與沒傳成 1、傳到一半 2、沒傳 3、略過 4、成功 5';

COMMENT ON COLUMN vncscp.vw_vncscp.retry_on IS '[machine] 上一次連不上：動作那一欄寫「再試一次」（這一台正在連線或傳送時畫面不寫）';

COMMENT ON COLUMN vncscp.vw_vncscp.retry_title IS '[machine]「再試一次」滑過看到的字：再連一次＋這一台';

COMMENT ON COLUMN vncscp.vw_vncscp.stop_title IS '[machine]「取消」滑過看到的字：取消＋這一台';

COMMENT ON COLUMN vncscp.vw_vncscp.viewed IS '[machine] 點選的就是這一台（ask.view）：下面的檔案、終端機對的是它，這一列標出來';

COMMENT ON COLUMN vncscp.vw_vncscp.at_text IS '[event][pick] 結束的時刻 YYYY-MM-DD HH:MM:SS';

COMMENT ON COLUMN vncscp.vw_vncscp.at_sort IS '[event][pick] 照時間排用的值';

COMMENT ON COLUMN vncscp.vw_vncscp.machine_title IS '[event][pick] 機台：名稱，沒填或移除了寫那一次連的 IP:Port';

COMMENT ON COLUMN vncscp.vw_vncscp.action_text IS '[event][pick] 動作：上傳、下載、連線、終端機';

COMMENT ON COLUMN vncscp.vw_vncscp.what_text IS '[event][pick] 內容：上傳是「N 個檔 · X KB → 遠端路徑」，下載是「N 個檔 · X KB ← 機台上的資料夾，存到 本機的資料夾」，連線是 IP:Port，終端機是那一行指令';

COMMENT ON COLUMN vncscp.vw_vncscp.took_text IS '[event][pick] 耗時（秒，一位小數）';

COMMENT ON COLUMN vncscp.vw_vncscp.took_sort IS '[event][pick] 照耗時排用的值：毫秒';

COMMENT ON COLUMN vncscp.vw_vncscp.note_text IS '[event][pick] 結果：成功，或沒成功的那一句（vncscp.vncscp_note）';

COMMENT ON COLUMN vncscp.vw_vncscp.note_ink IS '[event][pick] 結果的字色：出錯是 Danger，其他是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.result_ink IS '[pick] 右邊那一句結果的字色：出錯 Danger、取消這類沒出錯的 TextMuted、成功是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.machine_id IS '[cause] 那一筆的機台還在清單裡時是它的編號（看機台上的這個資料夾要連它），不在是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.machine_text IS '[pick] 機台：名稱（IP:Port）';

COMMENT ON COLUMN vncscp.vw_vncscp.reply_text IS '[pick][browse] 收到的回覆原文；沒有是破折號（browse 沒出錯是空字串）';

COMMENT ON COLUMN vncscp.vw_vncscp.reply_from IS '[pick][browse] 那個回覆是誰回的（Windows 回報的原文、UltraVNC 給的原因、UltraVNC 只回這一句或這個代碼）；沒有是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.from_on IS '[pick] 有寫誰回的';

COMMENT ON COLUMN vncscp.vw_vncscp.no_causes IS '[pick] 沒有可能的原因：寫破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.file_sum IS '[pick] 每個檔那一行：成功 a/b、建不出、機台上沒有、沒傳成、傳到一半、沒傳、略過各幾個；連線、終端機是破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.event_copy IS '[pick] 按複製時放進剪貼簿的字：一行一欄「欄名：值」，後面接可能的原因與每個檔';

COMMENT ON COLUMN vncscp.vw_vncscp.cause_text IS '[cause][reason] 那一條可能的原因';

COMMENT ON COLUMN vncscp.vw_vncscp.look_path IS '[cause]「看機台上的這個資料夾」打開哪一個資料夾；不是那一條是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.look_on IS '[cause] 這一條後面有「看機台上的這個資料夾」（那一台還在清單裡）';

COMMENT ON COLUMN vncscp.vw_vncscp.file_name IS '[arrival] 那個檔的相對路徑（滑過看全文）';

COMMENT ON COLUMN vncscp.vw_vncscp.file_label IS '[arrival] 檔名那一格的字：超過 60 個字從中間截（vncscp.vncscp_mid）';

COMMENT ON COLUMN vncscp.vw_vncscp.machine_count IS '[summary] 現在有幾台機台（不管搜尋）';

COMMENT ON COLUMN vncscp.vw_vncscp.has_machines IS '[summary] 有機台';

COMMENT ON COLUMN vncscp.vw_vncscp.no_machines IS '[summary] 還沒有機台';

COMMENT ON COLUMN vncscp.vw_vncscp.checked_count IS '[summary] 勾了幾台（含被搜尋藏起來的）';

COMMENT ON COLUMN vncscp.vw_vncscp.hidden_count IS '[summary] 勾了、但被搜尋藏起來的有幾台';

COMMENT ON COLUMN vncscp.vw_vncscp.hidden_on IS '[summary] 有勾了但被搜尋藏起來的';

COMMENT ON COLUMN vncscp.vw_vncscp.last_count IS '[summary] 上次傳的那一批（最後一次上傳或下載）現在還有幾台';

COMMENT ON COLUMN vncscp.vw_vncscp.last_title IS '[summary] 上次傳的那幾台，以頓號隔開';

COMMENT ON COLUMN vncscp.vw_vncscp.last_ids IS '[summary] 上次傳的那幾台的編號';

COMMENT ON COLUMN vncscp.vw_vncscp.has_last IS '[summary] 有上次傳的：顯示「改勾上次的 N 台」';

COMMENT ON COLUMN vncscp.vw_vncscp.can_up IS '[summary]「上傳」按得下去：沒在傳、勾了左邊的項目、勾了機台、勾的每一台都填了寫法對的遠端路徑、沒有等著選蓋掉或略過';

COMMENT ON COLUMN vncscp.vw_vncscp.can_down IS '[summary]「下載」按得下去：沒在傳、右邊列出了資料夾、勾了右邊的項目、勾了機台、選了本機的資料夾、沒有等著選蓋掉或略過';

COMMENT ON COLUMN vncscp.vw_vncscp.why_up IS '[summary] 不能上傳的第一個原因；能上傳是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.why_down IS '[summary] 不能下載的第一個原因；能下載是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.mid_note IS '[summary] 上傳、下載兩顆鈕下面那一行：按了會發生什麼，或為什麼不能按；傳送中寫這一次在傳什麼';

COMMENT ON COLUMN vncscp.vw_vncscp.tab_note IS '[summary] 分頁列右邊那一行：檔案是上傳到哪、下載存到哪，這一次開著時傳完一批之後寫那一批的結果（上傳完：N 台成功、N 台失敗、N 台取消）；終端機寫執行時機台上會看到什麼；紀錄是空字串。傳送中的總進度由畫面照 run_text、run_done、run_total_kb、run_at 寫';

COMMENT ON COLUMN vncscp.vw_vncscp.tab_ink IS '[summary] 那一行的字色：那一批有失敗的是 Danger，其他是 TextMuted';

COMMENT ON COLUMN vncscp.vw_vncscp.down_many IS '[summary] 勾了不只一台：下載時每台各存進以機台名稱命名的資料夾（machine 列的 save_name）';

COMMENT ON COLUMN vncscp.vw_vncscp.lock_text IS '[summary] 正在傳送時鎖住的原因（工具列右邊那一句）；沒在傳是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.run_text IS '[summary] 正在跑的那一批（ask.run）：完成 N/M 台 · 失敗 K 台 · 取消 J 台；沒在跑是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.run_done IS '[summary] 正在跑的那一批裡結束了而且成功的那幾台一共傳了幾位元組（還在傳的由畫面照進度加上去）';

COMMENT ON COLUMN vncscp.vw_vncscp.run_total_kb IS '[summary] 正在跑的那一批一共要傳多少 KB';

COMMENT ON COLUMN vncscp.vw_vncscp.run_at IS '[summary] 正在跑的那一批幾點開始的：HH:MM 上傳、HH:MM 下載';

COMMENT ON COLUMN vncscp.vw_vncscp.batch_ok IS '[summary] 這一次開著時最後傳完的那一批（ask.last）每一台都成功';

COMMENT ON COLUMN vncscp.vw_vncscp.batch_text IS '[summary] 那一批的結果：N 台成功、N 台失敗、N 台取消';

COMMENT ON COLUMN vncscp.vw_vncscp.batch_log IS '[summary] 那一批記進日誌的字：結果，後面一台一行寫沒成功的事實';

COMMENT ON COLUMN vncscp.vw_vncscp.cell_fault IS '[summary] 正在改的那一格（ask.cell）存不成的原因；能存是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.cell_note IS '[summary] 表格正上方那一句：哪一台的哪一欄沒存、為什麼；能存是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.cell_value IS '[summary] 那一格去掉前後空白之後要存的值；空的是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.cell_port IS '[summary] 那一格是 Port 而且能用時的數字';

COMMENT ON COLUMN vncscp.vw_vncscp.cell_changed IS '[summary] 那一格跟現在存著的不一樣（一樣就不用記）';

COMMENT ON COLUMN vncscp.vw_vncscp.log_count IS '[summary] 符合搜尋與日期的紀錄有幾筆';

COMMENT ON COLUMN vncscp.vw_vncscp.none_text IS '[summary] 紀錄沒有列時那一行：還沒有紀錄，或沒有符合的紀錄';

COMMENT ON COLUMN vncscp.vw_vncscp.add_closed IS '[summary] 新增機台那一列收著、有機台：顯示「新增機台」那一條';

COMMENT ON COLUMN vncscp.vw_vncscp.first_use IS '[summary] 還沒有機台、新增機台那一列收著：顯示第一次使用的說明';

COMMENT ON COLUMN vncscp.vw_vncscp.add_fault IS '[summary] 新增機台那一列打的字（ask.add）寫不成的原因；能寫是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.add_field IS '[summary] 寫不成時游標要放回去的那一格：ip、port';

COMMENT ON COLUMN vncscp.vw_vncscp.add_name IS '[summary] 要存的名稱；沒填是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.add_ip IS '[summary] 要存的 IP';

COMMENT ON COLUMN vncscp.vw_vncscp.add_port IS '[summary] 要存的 Port';

COMMENT ON COLUMN vncscp.vw_vncscp.add_done IS '[summary] 加入之後那一列底下那一句：已加入並勾選 名稱（IP:Port）';

COMMENT ON COLUMN vncscp.vw_vncscp.remove_text IS '[summary] 正在問要不要移除（ask.removing）時工具列那一句：移除 X？這台的 VNC 密碼一起刪掉，紀錄留著';

COMMENT ON COLUMN vncscp.vw_vncscp.scan_folder IS '[summary] 資料庫記著的本機資料夾（最後一列 scan），以 \ 結尾；還沒選過是空值。打開這一頁時照它讀';

COMMENT ON COLUMN vncscp.vw_vncscp.folder_text IS '[summary] 本機那一行寫的資料夾（ask.local.folder）；還沒選是破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.folder_on IS '[summary] 選了本機的資料夾';

COMMENT ON COLUMN vncscp.vw_vncscp.local_none IS '[summary] 本機的清單沒有列時那一行：還沒選資料夾、找不到這個資料夾、這個資料夾是空的';

COMMENT ON COLUMN vncscp.vw_vncscp.clash_on IS '[summary] 下載時本機已有同名的檔，等使用者選蓋掉或略過（ask.clash 有東西）';

COMMENT ON COLUMN vncscp.vw_vncscp.clash_title IS '[summary] 那一塊的第一行：本機已有同名的 N 個檔，沒有蓋掉';

COMMENT ON COLUMN vncscp.vw_vncscp.remote_none IS '[summary] 還沒點機台時右邊清單那一行：還沒有機台，或點上面一台機台';

COMMENT ON COLUMN vncscp.vw_vncscp.term_title IS '[browse] 終端機標題列：命令提示字元 － 機台（IP）；[summary] 還沒點機台時寫還沒有機台，或點上面一台機台';

COMMENT ON COLUMN vncscp.vw_vncscp.browse_none IS '[browse] 清單沒有列時那一行：傳送中、正在連線、正在讀取、這個資料夾是空的；其他是破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.browse_note IS '[browse] 位置後面那一句：正在看的資料夾不能當遠端路徑的原因與現在的遠端路徑；沒有是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.note_on IS '[browse] 有那一句';

COMMENT ON COLUMN vncscp.vw_vncscp.fault_on IS '[browse] 連不上、列不出、建不出資料夾：顯示紅色那一塊';

COMMENT ON COLUMN vncscp.vw_vncscp.fault_title IS '[browse] 那一塊的第一行：連不上 IP:Port、UltraVNC 拒絕登入 IP:Port、列不出 資料夾、建不出 資料夾，或 vncscp.vncscp_note 的那一句';

COMMENT ON COLUMN vncscp.vw_vncscp.name_fault IS '[browse] 新增資料夾那一格打的名稱（ask.browse.name）不能建的原因；能建是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.name_line IS '[browse] 新增資料夾那一列底下那一行：平常寫建在哪、不能有的字，按過建立而且不能建時換成原因';

COMMENT ON COLUMN vncscp.vw_vncscp.name_bad IS '[browse] 那一行是原因（紅字、紅框）';

COMMENT ON COLUMN vncscp.vw_vncscp.can_new IS '[browse] 右鍵有「新增資料夾」：讀到了、不是磁碟清單、沒在傳送、沒有等著選蓋掉或略過';

COMMENT ON COLUMN vncscp.vw_vncscp.drives IS '[browse] 正在看磁碟清單：不能勾';

COMMENT ON COLUMN vncscp.vw_vncscp.ready IS '[browse] 讀到了這個資料夾';

COMMENT ON COLUMN vncscp.vw_vncscp.follow_path IS '[browse] 走進這個資料夾之後遠端路徑要換成的值：讀到了、能當遠端路徑、跟現在的不一樣才有，其他是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.browse_log IS '[browse] 記進日誌的事實：哪一台、哪一個資料夾、怎麼結束、停在哪一步、機台回了什麼';

COMMENT ON COLUMN vncscp.vw_vncscp.away IS '[crumb] 不是正在看的那一段：可以按';

COMMENT ON COLUMN vncscp.vw_vncscp.mono IS '[crumb] 路徑的段用等寬字（「磁碟」那一段用介面字），前面有分隔的 ›';

COMMENT ON COLUMN vncscp.vw_vncscp.same_path IS '[crumb] 就是正在看的那一段：粗體、不能按';

COMMENT ON COLUMN vncscp.vw_vncscp.sort IS '每一種列各自的先後：[machine] 照登錄的先後；[local][entry] 資料夾（磁碟）在前、再照名稱；[event] 新的在前；[cause][reason] 照寫的順序；[arrival] 有問題的在前、再照檔名；[crumb] 從磁碟起；[clash] 照列出的順序；[keep] 照流水號；其他是 0';

-- 程式帳號（helix_app）讀這一支
GRANT SELECT ON vncscp.vw_vncscp TO helix_app;
