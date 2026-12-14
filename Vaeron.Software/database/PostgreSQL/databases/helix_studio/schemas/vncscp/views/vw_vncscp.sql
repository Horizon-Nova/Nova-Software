-- VNCSCP 主畫面：一種列一個 type，畫面只照 type 挑列、照 sort 排，每一格的字、照每一欄排用的值、能不能按、篩選與計數都在這裡算好
-- source 現在的來源；file 最後一次讀到的每一個檔；machine 要的那幾台機台（沒給編號是搜得到的，給了是那幾台，不管搜尋）；event 符合搜尋與日期的每一次送出或測試；
-- pick 右邊選到的那一筆（選過的還在就是它，不然是最新一筆失敗，都沒有是最新一筆）；cause 它的可能原因一條一列；arrival 它是送出時的每一個檔；
-- summary 一列（總數、勾選、能不能送與測、上次送的那一批、最後一批與正在跑的那一批、正在改的遠端路徑、新增機台那一列打的字能不能存）；
-- browse、crumb、entry、reason 機台上的資料夾（正在看的那一個、位置的每一段、裡面的每一項、沒成功的可能原因）；keep 封存先不帶走的列
-- 畫面上的值資料庫看不到：Store 查之前在同一個交易裡用 set_config('vncscp.ask', JSON, true) 交進來：
-- picked 勾了的每一台、query 機台的搜尋字、ids 只要這幾台、word／from／to 最近送出與測試的搜尋字與日期、pick 右邊選過的那一筆、path／path_machine 正在改的遠端路徑與哪一台、
-- browse 機台上的資料夾（哪一台、哪一個資料夾、讀到哪一步、沒成功的事實、從 UltraVNC 讀到的每一項、新增資料夾那一格）、mode 正在送或測、running 正在跑的每一台、run 正在跑的那一批、
-- open 新增機台那一列開著、removing 正在問要不要移除、add 新增機台那一列打的字（id 是正在編輯的那一台，新增是 0）
-- 送出與測試過完的月份封存成檔：日期範圍涵蓋到時，平台在同一個交易裡把讀到的列交進來（archive.archived('vncscp')），跟還在表裡的接在一起；
-- 機台的狀態、機台上的檔案、上次送的那一批、最後一批的結果照還在資料庫裡的 start／send／test／put 算：用到的那幾列由 keep 列列出，封存先不帶走，所以不必接封存的列
CREATE VIEW vncscp.vw_vncscp AS
WITH ask AS (
    -- 畫面上的值：沒交的照空的算
    SELECT coalesce(j -> 'picked', '[]'::jsonb) AS picked,
           lower(btrim(coalesce(j ->> 'query', ''))) AS query,
           CASE WHEN jsonb_typeof(j -> 'ids') = 'array' THEN j -> 'ids' END AS ids,
           lower(btrim(coalesce(j ->> 'word', ''))) AS word,
           nullif(j ->> 'from', '')::date AS day_from,
           nullif(j ->> 'to', '')::date AS day_to,
           coalesce(nullif(j ->> 'pick', '')::integer, 0) AS pick,
           coalesce(j ->> 'path', '') AS typed,
           coalesce(nullif(j ->> 'path_machine', '')::integer, 0) AS path_machine,
           CASE WHEN jsonb_typeof(j -> 'browse') = 'object' THEN j -> 'browse' ELSE '{}'::jsonb END AS browse,
           coalesce(j ->> 'mode', '') AS mode,
           coalesce(j -> 'running', '[]'::jsonb) AS running,
           nullif(j ->> 'run', '')::uuid AS run,
           coalesce((j ->> 'open')::boolean, false) AS open,
           coalesce((j ->> 'removing')::boolean, false) AS removing,
           CASE WHEN jsonb_typeof(j -> 'add') = 'object' THEN j -> 'add' ELSE '{}'::jsonb END AS add
      FROM (SELECT coalesce(nullif(current_setting('vncscp.ask', true), '')::jsonb, '{}'::jsonb) AS j) AS one),
scan AS (
    SELECT s.id, s.folder FROM vncscp.vncscp AS s WHERE s.type = 'scan' ORDER BY s.id DESC LIMIT 1),
file AS (
    SELECT f.* FROM vncscp.vncscp AS f JOIN scan AS s ON s.id = f.scan_id WHERE f.type = 'file'),
local AS (
    SELECT count(*)::integer AS file_count, sum(f.bytes)::bigint AS total_bytes, max(f.mtime) AS newest FROM file AS f),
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
-- 現在的每一台：沒有移除的；遠端路徑是最後一次換的；位址換了、換了 VNC 密碼之後，之前的連線結果不再算數
station AS (
    SELECT m.id, m.name, m.ip, m.port, m.address, m.title, p.id AS path_id, p.remote_path,
           greatest((SELECT max(v.id) FROM version AS v WHERE v.machine_id = m.id AND v.type = 'edit' AND (v.ip, v.port) IS DISTINCT FROM (v.was_ip, v.was_port)),
                    (SELECT max(k.id) FROM vncscp.vncscp AS k WHERE k.type = 'secret' AND k.machine_id = m.id)) AS reset_id
      FROM machine AS m
      LEFT JOIN LATERAL (
            SELECT p.id, p.remote_path FROM vncscp.vncscp AS p
             WHERE p.type = 'path' AND p.machine_id = m.id ORDER BY p.id DESC LIMIT 1) AS p ON true
     WHERE NOT EXISTS (SELECT 1 FROM vncscp.vncscp AS d WHERE d.type = 'remove' AND d.machine_id = m.id)),
-- 每一次送出試過的每一個檔（含這一次交進來的封存列）
puts AS (
    SELECT p.* FROM vncscp.vncscp AS p WHERE p.type = 'put'
    UNION ALL
    SELECT * FROM jsonb_populate_recordset(NULL::vncscp.vncscp, archive.archived('vncscp')) AS a
     WHERE a.type = 'put' AND NOT EXISTS (SELECT 1 FROM vncscp.vncscp AS t WHERE t.id = a.id)),
-- 每一次送出（那一批的那一台）：送到幾個、建不出幾個（其中幾個的檔名有中文或全形字，只看檔名不看資料夾）、送到一半幾個、第一個建不出的檔名
tallied AS (
    SELECT p.batch, p.machine_id,
           count(*) FILTER (WHERE p.outcome = 'ok')::integer AS got,
           count(*) FILTER (WHERE p.outcome = 'cannot-create')::integer AS bad,
           count(*) FILTER (WHERE p.outcome = 'cannot-create' AND regexp_replace(p.relative, '^.*\\', '') ~ '[^\x01-\x7f]')::integer AS wide,
           count(*) FILTER (WHERE p.outcome = 'cut' AND coalesce(p.sent_bytes, 0) > 0)::integer AS half,
           (array_agg(regexp_replace(p.relative, '^.*\\', '') ORDER BY p.id) FILTER (WHERE p.outcome = 'cannot-create'))[1] AS bad_name
      FROM puts AS p
     GROUP BY p.batch, p.machine_id),
-- 每一台每一次送完或測完（還在資料庫裡的 send／test）：沒成功的那一句、算不算出錯、送的那一份最新的修改時間、送到幾個檔
done AS (
    SELECT r.id, r.machine_id, r.batch, r.type AS run_type, r.started_at, r.created_at, r.connected_ms, r.sent_bytes, r.outcome,
           r.step, r.detail, r.reply, r.ip || ':' || r.port AS address,
           k.newest AS sent_mtime, k.file_count, coalesce(t.got, 0) AS got,
           vncscp.vncscp_note(r.outcome, r.step, r.detail, r.ip || ':' || r.port, (extract(epoch FROM r.created_at - r.started_at) * 1000)::bigint, r.sent_bytes, k.total_bytes,
                           k.file_count, coalesce(t.got, 0), coalesce(t.bad, 0), coalesce(t.half, 0), t.bad_name) AS note,
           r.outcome <> 'ok' AND NOT (r.outcome IN ('cancelled', 'stopped') AND coalesce(r.sent_bytes, 0) = 0) AS danger
      FROM vncscp.vncscp AS r
      LEFT JOIN LATERAL (
            SELECT count(*)::integer AS file_count, sum(f.bytes)::bigint AS total_bytes, max(f.mtime) AS newest
              FROM vncscp.vncscp AS f WHERE f.type = 'file' AND f.scan_id = r.scan_id) AS k ON true
      LEFT JOIN tallied AS t ON t.batch = r.batch AND t.machine_id = r.machine_id
     WHERE r.type IN ('send', 'test')),
-- 每一台最後一次送或測：沒成功就是它現在的狀態
latest AS (
    SELECT DISTINCT ON (r.machine_id) r.id, r.machine_id, r.note, r.danger, r.created_at
      FROM done AS r
      JOIN station AS s ON s.id = r.machine_id
     WHERE r.id > coalesce(s.reset_id, 0)
     ORDER BY r.machine_id, r.id DESC),
-- 每一台最後一次成功：登入花了幾毫秒、登入成功的時刻
ping AS (
    SELECT DISTINCT ON (r.machine_id) r.id, r.machine_id, r.connected_ms, r.started_at + r.connected_ms * interval '1 millisecond' AS ping_at
      FROM done AS r
      JOIN station AS s ON s.id = r.machine_id
     WHERE r.id > coalesce(s.reset_id, 0) AND r.outcome = 'ok'
     ORDER BY r.machine_id, r.id DESC),
-- 機台那份：換過遠端路徑之後最後一次送成功的那一次
delivered AS (
    SELECT DISTINCT ON (r.machine_id) r.id, r.machine_id, r.sent_mtime, r.created_at
      FROM done AS r
      JOIN station AS s ON s.id = r.machine_id
     WHERE r.run_type = 'send' AND r.outcome = 'ok' AND r.id > coalesce(s.path_id, 0)
     ORDER BY r.machine_id, r.id DESC),
-- 換過遠端路徑之後最後一次動到機台上的檔案：送成功，或送了一部分（停了、有檔建不出）就不完整，帶著送到幾個、一共幾個
touched AS (
    SELECT DISTINCT ON (r.machine_id) r.id, r.machine_id, r.outcome <> 'ok' AS partial, r.got, r.file_count
      FROM done AS r
      JOIN station AS s ON s.id = r.machine_id
     WHERE r.run_type = 'send' AND (r.outcome = 'ok' OR coalesce(r.sent_bytes, 0) > 0 OR r.got > 0) AND r.id > coalesce(s.path_id, 0)
     ORDER BY r.machine_id, r.id DESC),
-- 上次送的那一批：最後一次按「送到勾選的」的那幾台
last_send AS (
    SELECT r.batch FROM done AS r WHERE r.run_type = 'send' ORDER BY r.id DESC LIMIT 1),
-- 最後一批（送出或測試）：最後一台結束的那一批
last_batch AS (
    SELECT r.batch FROM done AS r ORDER BY r.id DESC LIMIT 1),
-- 最後一批每一台怎麼結束；按了全部取消的那一批不寫「送完」
tally AS (
    SELECT count(*) FILTER (WHERE r.outcome = 'ok') AS ok,
           count(*) FILTER (WHERE r.outcome NOT IN ('ok', 'cancelled', 'stopped')) AS bad,
           count(*) FILTER (WHERE r.outcome IN ('cancelled', 'stopped')) AS stop,
           coalesce(bool_or(r.outcome = 'stopped'), false) AS stopped,
           min(r.run_type) AS run_type
      FROM done AS r
     WHERE r.batch = (SELECT b.batch FROM last_batch AS b)),
-- 最後一批每一台沒成功的事實，一台一行（記進日誌）：機台名稱與那一次連的 IP:Port、停在哪一步、沒成功的那一句、那一句沒寫到的對象或原文、收到的回覆、結束的代碼
fails AS (
    SELECT string_agg(coalesce(m.name || ' ', '') || r.address
                      || coalesce(' · 停在「' || CASE r.step
                                                     WHEN 'version' THEN '版本'
                                                     WHEN 'auth' THEN '驗證方式'
                                                     WHEN 'challenge' THEN '密碼挑戰'
                                                     WHEN 'result' THEN '登入結果'
                                                     WHEN 'session' THEN '工作階段'
                                                     WHEN 'mkdir' THEN '建資料夾'
                                                     WHEN 'offer' THEN '問要不要收檔'
                                                     WHEN 'send' THEN '送檔內容'
                                                     ELSE r.step END || '」', '')
                      || '：' || coalesce(r.note, r.outcome)
                      || CASE WHEN r.detail IS NOT NULL AND strpos(coalesce(r.note, ''), r.detail) = 0 AND strpos(coalesce(r.reply, ''), r.detail) = 0 THEN ' · ' || r.detail ELSE '' END
                      || CASE WHEN r.reply IS NOT NULL THEN ' · 收到的回覆：' || r.reply ELSE '' END
                      || '（' || r.outcome || '）', chr(10) ORDER BY r.id) AS lines
      FROM done AS r
      LEFT JOIN machine AS m ON m.id = r.machine_id
     WHERE r.batch = (SELECT b.batch FROM last_batch AS b) AND r.outcome <> 'ok'),
-- 正在跑的那一批（ask.run）：開始了幾台（start）、結束的每一台怎麼結束（send／test）、送成功的送了多少、一共要送多少、幾點開始
run AS (
    SELECT count(*) FILTER (WHERE r.type = 'start') AS started,
           count(*) FILTER (WHERE r.type IN ('send', 'test') AND r.outcome = 'ok') AS ok,
           count(*) FILTER (WHERE r.type IN ('send', 'test') AND r.outcome NOT IN ('ok', 'cancelled', 'stopped')) AS bad,
           count(*) FILTER (WHERE r.type IN ('send', 'test') AND r.outcome IN ('cancelled', 'stopped')) AS stop,
           coalesce(sum(r.sent_bytes) FILTER (WHERE r.type = 'send' AND r.outcome = 'ok'), 0)::bigint AS done_bytes,
           coalesce(sum(r.bytes) FILTER (WHERE r.type = 'start'), 0)::bigint AS total_bytes,
           min(r.created_at) FILTER (WHERE r.type = 'start') AS at
      FROM vncscp.vncscp AS r
     WHERE r.type IN ('start', 'send', 'test') AND r.batch = (SELECT a.run FROM ask AS a)),
-- 現在的樣子還要用、封存先不帶走的 send／test：上面每一台最後一次、最後一次成功、送達與動到檔案的那一次，上次送的那一批與最後一批的每一台
held_run AS (
    SELECT l.id FROM latest AS l
    UNION
    SELECT p.id FROM ping AS p
    UNION
    SELECT d.id FROM delivered AS d
    UNION
    SELECT t.id FROM touched AS t
    UNION
    SELECT r.id FROM done AS r WHERE r.batch = (SELECT b.batch FROM last_send AS b) OR r.batch = (SELECT b.batch FROM last_batch AS b)),
-- 那幾次的開始與送出的每一個檔也先留著（機台上的檔案寫送到幾個要用）
held AS (
    SELECT h.id FROM held_run AS h
    UNION
    SELECT p.id FROM vncscp.vncscp AS p JOIN done AS r ON r.batch = p.batch AND r.machine_id = p.machine_id
     WHERE p.type IN ('put', 'start') AND r.id IN (SELECT h.id FROM held_run AS h)),
-- 現在的每一台，與畫面上勾了沒、搜得到沒、在不在上次送的那一批
board AS (
    SELECT s.*,
           s.id IN (SELECT one::integer FROM ask AS a CROSS JOIN LATERAL jsonb_array_elements_text(a.picked) AS one) AS checked,
           (SELECT a.query FROM ask AS a) = '' OR strpos(lower(coalesce(s.name, '') || chr(10) || s.address || chr(10) || coalesce(s.remote_path, '')), (SELECT a.query FROM ask AS a)) > 0 AS shown,
           s.id IN (SELECT r.machine_id FROM done AS r WHERE r.run_type = 'send' AND r.batch = (SELECT b.batch FROM last_send AS b)) AS in_last
      FROM station AS s),
-- 機台表要列的那幾台：給了編號是那幾台（送出、測試、編輯、移除、瀏覽用，不管搜尋），沒給是搜得到的
listed AS (
    SELECT b.*
      FROM board AS b CROSS JOIN ask AS k
     WHERE (k.ids IS NULL AND b.shown)
        OR (k.ids IS NOT NULL AND b.id IN (SELECT one::integer FROM jsonb_array_elements_text(k.ids) AS one))),
-- 給了編號時，每一台送的時候要先建的資料夾：遠端資料夾本身與每一個檔所在的每一層，從淺到深、同一個不分大小寫只建一次（跟 UltraVNC Viewer 一樣，已經有的機台回失敗，不影響）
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
                                    SELECT CASE WHEN strpos(f.relative, '\') > 0 THEN r.root || regexp_replace(f.relative, '\\[^\\]*$', '')
                                                WHEN r.root ~ '^[A-Za-z]:\\$' THEN r.root
                                                ELSE rtrim(r.root, '\') END,
                                           row_number() OVER (ORDER BY f.mtime DESC, f.relative COLLATE "zh-Hant-TW-x-icu", f.id)
                                      FROM file AS f) AS f
                             WHERE f.full_dir <> '') AS x
                     CROSS JOIN LATERAL generate_series(2, cardinality(x.parts)) AS d(depth)) AS p
             ORDER BY lower(p.dir), p.first, p.depth) AS d ON true
     WHERE (SELECT a.ids FROM ask AS a) IS NOT NULL
     GROUP BY l.id),
-- 每一次送出與測試（含這一次交進來的封存列）：沒成功的那一句、耗時、送的內容、每個檔送到沒有
history AS (
    SELECT h.*, (extract(epoch FROM h.created_at - h.started_at) * 1000)::bigint AS spent_ms
      FROM (SELECT * FROM vncscp.vncscp AS v WHERE v.type IN ('send', 'test')
            UNION ALL
            SELECT * FROM jsonb_populate_recordset(NULL::vncscp.vncscp, archive.archived('vncscp')) AS a
             WHERE a.type IN ('send', 'test') AND NOT EXISTS (SELECT 1 FROM vncscp.vncscp AS t WHERE t.id = a.id)) AS h),
said AS (
    SELECT h.id, h.type, h.created_at, h.remote_path, h.ip || ':' || h.port AS address, h.port, h.outcome, h.step, h.detail, h.reply, h.batch, h.machine_id, h.scan_id,
           coalesce(m.title, h.ip || ':' || h.port) AS title,
           k.file_count, k.total_bytes, coalesce(t.got, 0) AS got, coalesce(t.bad, 0) AS bad, coalesce(t.wide, 0) AS wide, coalesce(t.half, 0) AS half,
           regexp_replace(coalesce(h.remote_path, ''), '\\*$', '') || '\' AS folder,
           vncscp.vncscp_note(h.outcome, h.step, h.detail, h.ip || ':' || h.port, h.spent_ms, h.sent_bytes, k.total_bytes,
                           k.file_count, coalesce(t.got, 0), coalesce(t.bad, 0), coalesce(t.half, 0), t.bad_name) AS note,
           h.outcome <> 'ok' AND NOT (h.outcome IN ('cancelled', 'stopped') AND coalesce(h.sent_bytes, 0) = 0) AS danger,
           CASE WHEN h.type = 'test' AND h.outcome = 'ok' THEN h.connected_ms ELSE h.spent_ms END AS took_ms
      FROM history AS h
      LEFT JOIN machine AS m ON m.id = h.machine_id
      LEFT JOIN LATERAL (
            SELECT count(*)::integer AS file_count, sum(f.bytes)::bigint AS total_bytes
              FROM vncscp.vncscp AS f WHERE f.type = 'file' AND f.scan_id = h.scan_id) AS k ON true
      LEFT JOIN tallied AS t ON t.batch = h.batch AND t.machine_id = h.machine_id),
event AS (
    SELECT s.*,
           to_char(s.created_at, 'YYYY-MM-DD HH24:MI:SS') AS at_text,
           CASE s.type WHEN 'send' THEN '送出' ELSE '測試連線' END AS action_text,
           CASE s.type WHEN 'send' THEN s.file_count || ' 個檔 · ' || vncscp.vncscp_kb(s.total_bytes) || ' KB → ' || coalesce(s.remote_path, '') ELSE s.address END AS what_text,
           to_char(s.took_ms / 1000.0, 'FM999990.0') || ' 秒' AS took_text,
           coalesce(s.note, '成功') AS note_text
      FROM said AS s),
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
           -- 收到的回覆：照原文，寫是誰回的；UltraVNC 建不出、拒絕登入時只回一句，沒有說原因
           CASE WHEN c.outcome IN ('ok', 'cancelled', 'stopped') THEN '—'
                WHEN c.outcome = 'cannot-create' THEN '建不出檔案'
                WHEN c.outcome = 'password' THEN 'UltraVNC 拒絕登入'
                ELSE coalesce(nullif(c.reply, ''), '—') END AS reply_text,
           CASE WHEN c.outcome IN ('cannot-create', 'password') THEN 'UltraVNC 只回這一句，沒有說原因'
                WHEN nullif(c.reply, '') IS NULL OR c.outcome IN ('ok', 'cancelled', 'stopped') THEN ''
                WHEN c.outcome IN ('unreachable', 'refused', 'closed', 'write-stalled', 'error') THEN 'Windows 回報的原文'
                WHEN c.outcome IN ('rejected', 'aborted') THEN 'UltraVNC 給的原因'
                ELSE '' END AS reply_from,
           -- 可能的原因：原因不確定的才列；資料看得出的寫在那一條後面
           CASE WHEN c.outcome = 'cannot-create' THEN array_remove(ARRAY[
                    CASE WHEN c.wide > 0 AND c.wide = c.bad THEN '檔名有中文或全形字：建不出的 ' || c.bad || ' 個都是'
                         WHEN c.wide > 0 THEN '檔名有中文或全形字：建不出的 ' || c.bad || ' 個裡有 ' || c.wide || ' 個' END,
                    'UltraVNC 在機台上用的帳號沒有 ' || c.folder || ' 的寫入權限',
                    '機台上沒有 ' || c.folder,
                    '機台上有程式開著同名的檔（例：程式還在跑，dll 換不掉）'], NULL)
                WHEN c.outcome IN ('unreachable', 'refused') THEN ARRAY['機台沒開機或網路不通', '機台上的 UltraVNC 沒有在跑',
                    'IP 或 Port 跟機台上 UltraVNC 設定的不一樣（現在填 ' || c.port || '）', '機台的防火牆擋住 ' || c.port]
                WHEN c.outcome = 'closed' THEN ARRAY['網路斷了', 'UltraVNC 被關掉或重新啟動', '機台重新開機']
                WHEN c.outcome = 'password' THEN ARRAY['VNC 密碼跟機台上 UltraVNC 設的不一樣（右鍵 › 編輯… 改）', '還沒填 VNC 密碼', '機台上的 UltraVNC 改過密碼']
                ELSE ARRAY[]::text[] END AS causes,
           -- 「機台上沒有 X」是第幾條：旁邊「看機台上的這個資料夾」打開 X（那一台還在清單裡才有）
           CASE WHEN c.outcome = 'cannot-create' THEN c.folder END AS look_path,
           CASE WHEN c.outcome = 'cannot-create' THEN CASE WHEN c.wide > 0 THEN 3 ELSE 2 END END AS look_at,
           (SELECT st.id FROM station AS st WHERE st.id = c.machine_id) AS live_machine,
           CASE WHEN c.type <> 'send' THEN '—'
                ELSE array_to_string(ARRAY['送到 ' || c.got || '/' || c.file_count,
                                           CASE WHEN c.bad > 0 THEN '建不出 ' || c.bad END,
                                           CASE WHEN c.half > 0 THEN '送到一半 ' || c.half END,
                                           CASE WHEN c.file_count - c.got - c.bad - c.half > 0 THEN '沒送 ' || (c.file_count - c.got - c.bad - c.half) END], ' · ') END AS file_sum
      FROM (SELECT f.* FROM found AS f CROSS JOIN ask AS k ORDER BY f.id = k.pick DESC, f.danger DESC, f.at LIMIT 1) AS c),
-- 選到的那一次送出的每一個檔：試過的照 put 那一列，沒有那一列的就是沒送
arrival AS (
    SELECT f.id, f.relative, f.bytes, p.outcome, p.sent_bytes,
           CASE WHEN p.outcome = 'ok' THEN 3 WHEN p.outcome = 'cannot-create' THEN 0 WHEN p.outcome = 'cut' AND coalesce(p.sent_bytes, 0) > 0 THEN 1 ELSE 2 END AS rank
      FROM chosen AS s
      JOIN vncscp.vncscp AS f ON f.type = 'file' AND f.scan_id = s.scan_id
      LEFT JOIN puts AS p ON p.batch = s.batch AND p.machine_id = s.machine_id AND p.relative = f.relative
     WHERE s.type = 'send'),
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
                     '每個檔：' || e.file_sum || coalesce((SELECT string_agg(chr(10) || a.relative || '　'
                                                                            || CASE a.rank WHEN 3 THEN '送到了' WHEN 0 THEN '建不出'
                                                                                           WHEN 1 THEN '送到一半 · ' || floor(a.sent_bytes * 100.0 / greatest(a.bytes, 1)) || '%' ELSE '沒送' END,
                                                                            '' ORDER BY a.rank, a.relative)
                                                              FROM arrival AS a), '')) AS text
      FROM chosen AS e),
-- 新增機台那一列打的字：去掉前後空白；Port 要是 1 到 65535 的數字；同一個 IP:Port 不能有兩台（編輯時不算它自己）
typed_add AS (
    SELECT t.*, CASE WHEN t.port_text ~ '^[0-9]{1,9}$' AND t.port_text::integer BETWEEN 1 AND 65535 THEN t.port_text::integer END AS port
      FROM (SELECT coalesce(nullif(a.add ->> 'id', '')::integer, 0) AS id,
                   btrim(coalesce(a.add ->> 'name', '')) AS name,
                   btrim(coalesce(a.add ->> 'ip', '')) AS ip,
                   btrim(coalesce(a.add ->> 'port', '')) AS port_text,
                   a.mode
              FROM ask AS a) AS t),
checked_add AS (
    SELECT t.*,
           (SELECT s.id FROM station AS s WHERE s.id = t.id) AS held,
           (SELECT s.name FROM station AS s WHERE s.id = t.id) AS was_name,
           (SELECT s.ip FROM station AS s WHERE s.id = t.id) AS was_ip,
           (SELECT s.port FROM station AS s WHERE s.id = t.id) AS was_port,
           EXISTS (SELECT 1 FROM station AS s WHERE s.id <> t.id AND t.port IS NOT NULL AND s.address = t.ip || ':' || t.port) AS same,
           (SELECT '（' || s.name || '）' FROM station AS s WHERE s.id <> t.id AND t.port IS NOT NULL AND s.address = t.ip || ':' || t.port AND s.name IS NOT NULL ORDER BY s.id LIMIT 1) AS same_name
      FROM typed_add AS t),
-- 寫不成的原因，照順序只寫第一條；field 是要把游標放回去的那一格
add_fault AS (
    SELECT c.*,
           CASE WHEN c.id > 0 AND c.mode = 'send' THEN '傳送中，完成或取消後才能改'
                WHEN c.id > 0 AND c.mode <> '' THEN '測試連線中，完成或取消後才能改'
                WHEN c.id > 0 AND c.held IS NULL THEN '找不到這一台，可能已經移除了'
                WHEN c.ip = '' THEN '先填 IP，例如 192.168.10.23'
                WHEN c.port_text = '' THEN '先填 Port，機台上 UltraVNC 用的那個，例如 5900'
                WHEN c.port IS NULL THEN 'Port「' || c.port_text || '」不能用：要是 1 到 65535 的數字'
                WHEN c.same THEN c.ip || ':' || c.port || ' 已經在清單裡' || coalesce(c.same_name, '') END AS fault,
           CASE WHEN c.id > 0 AND (c.mode <> '' OR c.held IS NULL) THEN ''
                WHEN c.ip = '' THEN 'ip'
                WHEN c.port_text = '' OR c.port IS NULL THEN 'port'
                WHEN c.same THEN 'ip'
                ELSE '' END AS field
      FROM checked_add AS c),
-- 機台上的資料夾：正在看哪一台、哪一個資料夾、讀到哪一步（connect 連線中、list 讀取中、ready 讀到了、fail 沒成功）、沒成功的事實、讀到的每一項、新增資料夾那一格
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
           nullif(a.browse ->> 'machine', '')::integer IN (SELECT one::integer FROM jsonb_array_elements_text(a.running) AS one) AS busy
      FROM ask AS a
     WHERE a.browse ? 'machine'),
entry AS (
    SELECT e.value ->> 'name' AS name,
           coalesce((e.value ->> 'dir')::boolean, false) AS dir,
           coalesce((e.value ->> 'drive')::boolean, false) AS drive,
           nullif(e.value ->> 'size', '')::bigint AS size,
           nullif(e.value ->> 'mtime', '')::timestamp with time zone AS mtime,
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
    SELECT b.*, m.title, m.address, m.port, coalesce(m.remote_path, '') AS remote_path,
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
                WHEN b.outcome = 'mkdir' THEN array_remove(ARRAY[
                    CASE WHEN b.made ~ '[^\x01-\x7f]' THEN '名稱有中文或全形字' END,
                    'UltraVNC 在機台上用的帳號沒有 ' || b.dir || ' 的寫入權限',
                    '機台上已經有同名的檔或資料夾'], NULL)
                WHEN b.outcome IN ('unreachable', 'refused') THEN ARRAY['機台沒開機或網路不通', '機台上的 UltraVNC 沒有在跑',
                    'IP 或 Port 跟機台上 UltraVNC 設定的不一樣（現在填 ' || m.port || '）', '機台的防火牆擋住 ' || m.port]
                WHEN b.outcome = 'closed' THEN ARRAY['網路斷了', 'UltraVNC 被關掉或重新啟動', '機台重新開機']
                WHEN b.outcome = 'password' THEN ARRAY['VNC 密碼跟機台上 UltraVNC 設的不一樣（右鍵 › 編輯… 改）', '還沒填 VNC 密碼', '機台上的 UltraVNC 改過密碼']
                ELSE ARRAY[]::text[] END AS causes
      FROM peek AS b
      LEFT JOIN station AS m ON m.id = b.machine_id)
SELECT ('source')::character varying(7) AS type,
       (s.id)::integer AS id,
       (s.folder)::character varying(32767) AS local_path,
       (coalesce(s.folder, '—'))::character varying(32767) AS folder_text,
       (CASE WHEN l.file_count = 0 THEN '' ELSE l.file_count || ' 個檔 · ' || vncscp.vncscp_kb(l.total_bytes) || ' KB · 最新 ' || vncscp.vncscp_when(l.newest) END)::text AS source_text,
       (l.file_count)::integer AS file_count,
       (coalesce(l.total_bytes, 0))::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (NULL)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (0)::bigint AS sort
  FROM (SELECT 1) AS one
  LEFT JOIN scan AS s ON true
 CROSS JOIN local AS l
UNION ALL
SELECT ('file')::character varying(7) AS type,
       (f.id)::integer AS id,
       (f.local_path)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (f.relative)::character varying(32767) AS file_name,
       (vncscp.vncscp_mid(f.relative, 44))::text AS file_label,
       (vncscp.vncscp_kb(f.bytes) || ' KB')::character varying(24) AS size_text,
       (f.bytes)::bigint AS size_sort,
       (vncscp.vncscp_when(f.mtime))::character varying(16) AS mtime_text,
       (f.mtime)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (NULL)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (row_number() OVER (ORDER BY f.mtime DESC, f.relative COLLATE "zh-Hant-TW-x-icu", f.id))::bigint AS sort
  FROM file AS f
UNION ALL
SELECT ('machine')::character varying(7) AS type,
       (b.id)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (b.name)::character varying(50) AS name,
       (b.title)::character varying(51) AS title,
       (b.address)::character varying(51) AS address,
       (b.ip)::character varying(45) AS ip,
       (b.port)::integer AS port,
       ((SELECT string_agg(lpad(one.part, greatest(3, length(one.part)), '0'), '.' ORDER BY one.at) FROM unnest(string_to_array(b.ip, '.')) WITH ORDINALITY AS one(part, at)) || ':' || lpad(b.port::text, 5, '0'))::character varying(64) AS addr_sort,
       (CASE WHEN b.id = k.path_machine AND vncscp.vncscp_path_fault(k.typed) IS NOT NULL THEN k.typed ELSE coalesce(b.remote_path, '') END)::character varying(32767) AS remote_path,
       (coalesce(b.remote_path, '還沒填遠端路徑'))::character varying(32767) AS path_title,
       (b.id = k.path_machine AND vncscp.vncscp_path_fault(k.typed) IS NOT NULL)::boolean AS path_bad,
       (CASE WHEN coalesce(b.remote_path, '') <> '' AND vncscp.vncscp_path_fault(b.remote_path) IS NULL THEN regexp_replace(b.remote_path, '\\+$', '') || '\' ELSE '' END)::character varying(32767) AS start_dir,
       (regexp_replace(coalesce(b.remote_path, ''), '[\\/]+$', '') || '\')::character varying(32767) AS send_root,
       (ds.dirs)::text[] AS send_dirs,
       (CASE WHEN coalesce(t.partial, false) THEN '不完整' || CASE WHEN t.file_count > 0 THEN ' · ' || t.got || '/' || t.file_count || ' 個檔' ELSE '' END
                    WHEN b.remote_path IS NOT NULL AND d.created_at IS NULL THEN '還沒送過'
                    WHEN l.newest IS NULL OR d.sent_mtime IS NULL THEN '—'
                    WHEN l.newest = d.sent_mtime THEN '跟本機一樣'
                    ELSE CASE WHEN l.newest > d.sent_mtime THEN '比本機舊 ' ELSE '比本機新 ' END
                         || CASE WHEN g.gap_s < 60 THEN g.gap_s || ' 秒'
                                 WHEN g.gap_s < 3600 THEN g.gap_s / 60 || ' 分鐘'
                                 WHEN g.gap_s < 86400 THEN g.gap_s / 3600 || ' 小時 ' || g.gap_s / 60 % 60 || ' 分鐘'
                                 ELSE g.gap_s / 86400 || ' 天 ' || g.gap_s / 3600 % 24 || ' 小時' END END)::character varying(32) AS copy_text,
       ('機台那份 ' || vncscp.vncscp_when(d.sent_mtime) || ' · 上次送達 ' || vncscp.vncscp_when(d.created_at))::text AS copy_title,
       (CASE WHEN coalesce(t.partial, false) THEN -1000000000000000 ELSE -(extract(epoch FROM d.sent_mtime) * 1000)::bigint END)::bigint AS copy_sort,
       (CASE WHEN coalesce(t.partial, false) THEN 'Danger' END)::character varying(6) AS copy_ink,
       (CASE WHEN lt.note IS NOT NULL THEN lt.note WHEN p.connected_ms IS NOT NULL THEN '已連線 · ' || p.connected_ms || ' ms · ' || vncscp.vncscp_at(p.ping_at) ELSE '—' END)::text AS state_text,
       (CASE WHEN lt.note IS NOT NULL THEN vncscp.vncscp_at(lt.created_at) || '：' || lt.note WHEN p.connected_ms IS NOT NULL THEN '已連線 · ' || p.connected_ms || ' ms · ' || vncscp.vncscp_at(p.ping_at) ELSE '—' END)::text AS state_title,
       (CASE WHEN lt.note IS NOT NULL AND lt.danger THEN 'Danger' WHEN lt.note IS NOT NULL THEN 'TextMuted' END)::character varying(9) AS state_ink,
       (CASE WHEN lt.note IS NOT NULL AND lt.danger THEN 1000000000000 ELSE p.connected_ms END)::bigint AS state_sort,
       (b.checked)::boolean AS picked,
       ('取消' || b.title)::text AS stop_title,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (NULL)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (b.id)::bigint AS sort
  FROM listed AS b
 CROSS JOIN local AS l
 CROSS JOIN ask AS k
  LEFT JOIN dirs AS ds ON ds.id = b.id
  LEFT JOIN delivered AS d ON d.machine_id = b.id
  LEFT JOIN touched AS t ON t.machine_id = b.id
  LEFT JOIN latest AS lt ON lt.machine_id = b.id
  LEFT JOIN ping AS p ON p.machine_id = b.id
 CROSS JOIN LATERAL (SELECT round(abs(extract(epoch FROM l.newest - d.sent_mtime)))::bigint AS gap_s) AS g
UNION ALL
SELECT ('event')::character varying(7) AS type,
       (e.id)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
       (e.at_text)::character varying(19) AS at_text,
       (e.created_at)::timestamp with time zone AS at_sort,
       (e.title)::character varying(51) AS machine_title,
       (e.action_text)::character varying(4) AS action_text,
       (e.what_text)::text AS what_text,
       (e.took_text)::character varying(16) AS took_text,
       (e.took_ms)::bigint AS took_sort,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (NULL)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (e.at)::bigint AS sort
  FROM found AS e
UNION ALL
SELECT ('pick')::character varying(7) AS type,
       (e.id)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
       (e.at_text)::character varying(19) AS at_text,
       (e.created_at)::timestamp with time zone AS at_sort,
       (e.title)::character varying(51) AS machine_title,
       (e.action_text)::character varying(4) AS action_text,
       (e.what_text)::text AS what_text,
       (e.took_text)::character varying(16) AS took_text,
       (e.took_ms)::bigint AS took_sort,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (NULL)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (0)::bigint AS sort
  FROM chosen AS e
  LEFT JOIN told AS c ON c.id = e.id
UNION ALL
SELECT ('cause')::character varying(7) AS type,
       (c.at::integer)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (e.title)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (NULL)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (c.at)::bigint AS sort
  FROM chosen AS e
 CROSS JOIN LATERAL unnest(e.causes) WITH ORDINALITY AS c(text, at)
UNION ALL
SELECT ('arrival')::character varying(7) AS type,
       (a.id)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (a.relative)::character varying(32767) AS file_name,
       (vncscp.vncscp_mid(a.relative, 60))::text AS file_label,
       (vncscp.vncscp_kb(a.bytes) || ' KB')::character varying(24) AS size_text,
       (a.bytes)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (CASE a.rank WHEN 3 THEN '送到了' WHEN 0 THEN '建不出' WHEN 1 THEN '送到一半 · ' || floor(a.sent_bytes * 100.0 / greatest(a.bytes, 1)) || '%' ELSE '沒送' END)::text AS state_text,
       (NULL)::text AS state_title,
       (CASE a.rank WHEN 0 THEN 'Danger' WHEN 1 THEN 'Danger' WHEN 2 THEN 'TextMuted' END)::character varying(9) AS state_ink,
       (a.rank)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (NULL)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (row_number() OVER (ORDER BY a.rank, a.relative COLLATE "zh-Hant-TW-x-icu", a.id))::bigint AS sort
  FROM arrival AS a
UNION ALL
SELECT ('summary')::character varying(7) AS type,
       (NULL)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (EXISTS (SELECT 1 FROM station AS m WHERE m.id = k.path_machine) AND vncscp.vncscp_path_fault(k.typed) IS NOT NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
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
       (a.machine_count)::integer AS machine_count,
       (a.machine_count > 0)::boolean AS has_machines,
       (a.machine_count = 0)::boolean AS no_machines,
       (a.checked_count)::integer AS checked_count,
       (a.hidden_count)::integer AS hidden_count,
       (a.hidden_count > 0)::boolean AS hidden_on,
       (CASE WHEN a.checked_count = 1 AND jsonb_array_length(k.picked) = 1 THEN a.one_checked ELSE 0 END)::integer AS one_id,
       (a.checked_count = 1 AND NOT k.removing)::boolean AS one_on,
       (y.why)::text AS why_text,
       (k.mode = '' AND a.checked_count > 0)::boolean AS can_test,
       (k.mode = '' AND y.why = '')::boolean AS can_send,
       (CASE WHEN y.why <> '' THEN y.why WHEN t.run_type = 'send' AND NOT t.stopped THEN '送完：' || w.parts ELSE '' END)::text AS send_note,
       (y.why = '' AND t.bad > 0)::boolean AS send_danger,
       (CASE k.mode WHEN '' THEN NULL WHEN 'send' THEN '傳送中，完成或取消後才能改' ELSE '測試連線中，完成或取消後才能改' END)::text AS lock_text,
       (a.last_count)::integer AS last_count,
       (a.last_title)::text AS last_title,
       (a.last_ids)::integer[] AS last_ids,
       (a.last_count > 0)::boolean AS has_last,
       (w.parts)::text AS batch_text,
       (t.bad = 0 AND t.stop = 0)::boolean AS batch_ok,
       (w.parts || coalesce(chr(10) || f.lines, ''))::text AS batch_log,
       (CASE WHEN k.run IS NOT NULL THEN '完成 ' || r.ok || '/' || r.started || ' 台'
                    || CASE WHEN r.bad > 0 THEN ' · 失敗 ' || r.bad || ' 台' ELSE '' END
                    || CASE WHEN r.stop > 0 THEN ' · 取消 ' || r.stop || ' 台' ELSE '' END END)::text AS run_text,
       (r.done_bytes)::bigint AS run_done,
       (vncscp.vncscp_kb(r.total_bytes))::text AS run_total_kb,
       (to_char(r.at, 'HH24:MI') || ' 送出')::text AS run_at,
       (vncscp.vncscp_path_fault(k.typed))::text AS path_fault,
       ((SELECT m.title FROM station AS m WHERE m.id = k.path_machine) || '的遠端路徑沒存：' || vncscp.vncscp_path_fault(k.typed))::text AS path_note,
       (nullif(btrim(k.typed), ''))::character varying(32767) AS path_value,
       (EXISTS (SELECT 1 FROM station AS m WHERE m.id = k.path_machine AND coalesce(m.remote_path, '') <> btrim(k.typed)))::boolean AS path_changed,
       ((SELECT count(*) FROM found))::integer AS log_count,
       (CASE WHEN (SELECT count(*) FROM history) = 0 THEN '還沒有送出或測試過' ELSE '沒有符合的紀錄' END)::text AS none_text,
       (NOT k.open AND a.machine_count > 0)::boolean AS add_closed,
       (NOT k.open AND a.machine_count = 0)::boolean AS first_use,
       (coalesce(a.first_checked, a.first_machine, 0))::integer AS browse_first,
       (x.fault)::text AS add_fault,
       (x.field)::character varying(4) AS add_field,
       (nullif(x.name, ''))::character varying(50) AS add_name,
       (x.ip)::character varying(45) AS add_ip,
       (x.port)::integer AS add_port,
       ('已加入並勾選 ' || CASE WHEN x.name <> '' THEN x.name || '（' || x.ip || ':' || x.port || '）' ELSE x.ip || ':' || x.port END)::text AS add_done,
       (CASE WHEN x.name <> '' THEN x.name ELSE x.ip || ':' || x.port END)::text AS add_title,
       (CASE WHEN x.id > 0 THEN x.was_name IS DISTINCT FROM nullif(x.name, '') OR x.was_ip IS DISTINCT FROM x.ip OR x.was_port IS DISTINCT FROM x.port END)::boolean AS add_changed,
       (NULL)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (0)::bigint AS sort
  FROM (SELECT count(*) AS machine_count,
               count(*) FILTER (WHERE b.checked) AS checked_count,
               count(*) FILTER (WHERE b.checked AND NOT b.shown) AS hidden_count,
               count(*) FILTER (WHERE b.checked AND b.remote_path IS NULL) AS no_path,
               (array_agg(b.title ORDER BY b.id) FILTER (WHERE b.checked AND b.remote_path IS NULL))[1] AS no_path_title,
               min(b.id) FILTER (WHERE b.checked) AS one_checked,
               min(b.id) FILTER (WHERE b.checked) AS first_checked,
               min(b.id) AS first_machine,
               count(*) FILTER (WHERE b.in_last) AS last_count,
               string_agg(b.title, '、' ORDER BY b.id) FILTER (WHERE b.in_last) AS last_title,
               coalesce(array_agg(b.id ORDER BY b.id) FILTER (WHERE b.in_last), '{}') AS last_ids
          FROM board AS b) AS a
 CROSS JOIN local AS l
 CROSS JOIN tally AS t
 CROSS JOIN fails AS f
 CROSS JOIN run AS r
 CROSS JOIN ask AS k
 CROSS JOIN add_fault AS x
 CROSS JOIN LATERAL (
        SELECT array_to_string(ARRAY[
                   CASE WHEN t.ok > 0 THEN t.ok || ' 台成功' END,
                   CASE WHEN t.bad > 0 THEN t.bad || ' 台失敗' END,
                   CASE WHEN t.stop > 0 THEN t.stop || ' 台取消' END], '、') AS parts) AS w
 CROSS JOIN LATERAL (
        SELECT array_to_string(ARRAY[
                   CASE WHEN l.file_count = 0 THEN '還沒選來源' END,
                   CASE WHEN a.machine_count = 0 THEN '還沒有機台'
                        WHEN a.checked_count = 0 THEN '還沒勾機台'
                        WHEN a.no_path = 1 THEN a.no_path_title || ' 還沒填遠端路徑'
                        WHEN a.no_path > 1 THEN a.no_path_title || ' 等 ' || a.no_path || ' 台還沒填遠端路徑' END], '、') AS why) AS y
UNION ALL
SELECT ('browse')::character varying(7) AS type,
       (b.machine_id)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (coalesce(b.title, '—'))::character varying(51) AS title,
       (coalesce(b.address, ''))::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (b.remote_path)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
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
                    WHEN b.outcome = 'mkdir' THEN 'UltraVNC 只回這個代碼，沒有說原因'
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (b.here_fault)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (b.dir)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (CASE WHEN b.phase = 'connect' THEN '正在連線 ' || coalesce(b.address, '')
                    WHEN b.phase = 'list' THEN '正在讀取 ' || coalesce(nullif(b.dir, ''), '磁碟清單')
                    WHEN b.phase = 'ready' AND b.entries = 0 THEN '這個資料夾是空的'
                    ELSE '—' END)::text AS browse_none,
       (coalesce(CASE WHEN b.phase = 'ready' AND b.here_fault IS NOT NULL THEN b.dir || ' 設不成遠端路徑：' || b.here_fault
                    WHEN b.phase = 'ready' AND b.same THEN b.title || '的遠端路徑就是這裡' END, ''))::text AS browse_note,
       (b.phase = 'ready' AND b.here_fault IS NOT NULL)::boolean AS browse_bad,
       (b.same)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (coalesce(CASE WHEN b.phase <> 'fail' THEN NULL
                    WHEN b.outcome = 'list' THEN '列不出 ' || coalesce(nullif(b.dir, ''), '磁碟清單')
                    WHEN b.outcome = 'mkdir' THEN '建不出 ' || b.dir || b.made
                    WHEN b.outcome IN ('unreachable', 'refused') THEN '連不上 ' || coalesce(b.address, '')
                    WHEN b.outcome = 'password' THEN 'UltraVNC 拒絕登入 ' || coalesce(b.address, '')
                    ELSE vncscp.vncscp_note(b.outcome, b.step, b.detail, b.address, 0, 0, 0, 0, 0, 0, 0, NULL) END, ''))::text AS fault_title,
       (b.name_fault)::text AS name_fault,
       (CASE WHEN b.tried AND b.name_fault IS NOT NULL THEN b.name_fault ELSE '名稱不能有 \ / : * ? " < > |' END)::text AS name_line,
       (b.tried AND b.name_fault IS NOT NULL)::boolean AS name_bad,
       (CASE WHEN b.phase = 'ready' THEN b.entries::text ELSE '—' END)::text AS count_text,
       (b.phase IN ('connect', 'list'))::boolean AS reload_off,
       (b.phase <> 'ready' OR b.dir = '' OR b.busy)::boolean AS new_off,
       (b.phase <> 'ready' OR b.dir = '' OR b.here_fault IS NOT NULL OR b.busy OR b.mode <> '' OR b.same)::boolean AS use_off,
       (coalesce(b.title, '') || '（' || coalesce(b.address, '') || '）' || b.dir || b.made || '：' || concat_ws(' · ', b.outcome, b.detail, b.reply))::text AS browse_log,
       (0)::bigint AS sort
  FROM look AS b
UNION ALL
SELECT ('reason')::character varying(7) AS type,
       (c.at::integer)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (NULL)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (c.at)::bigint AS sort
  FROM look AS b
 CROSS JOIN LATERAL unnest(b.causes) WITH ORDINALITY AS c(text, at)
UNION ALL
SELECT ('crumb')::character varying(7) AS type,
       (c.at::integer)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (c.dir)::character varying(32767) AS here,
       (c.text)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (c.dir = b.dir)::boolean AS same_path,
       (c.dir <> b.dir)::boolean AS away,
       (c.at > 0)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (c.at)::bigint AS sort
  FROM crumb AS c CROSS JOIN peek AS b
UNION ALL
SELECT ('entry')::character varying(7) AS type,
       (e.at::integer)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (CASE WHEN NOT (e.dir OR e.drive) THEN vncscp.vncscp_kb(e.size) || ' KB' END)::character varying(24) AS size_text,
       (CASE WHEN NOT (e.dir OR e.drive) THEN e.size END)::bigint AS size_sort,
       (CASE WHEN e.mtime IS NOT NULL THEN vncscp.vncscp_when(e.mtime) END)::character varying(16) AS mtime_text,
       (e.mtime)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (CASE WHEN e.drive THEN e.name WHEN e.dir THEN b.dir || e.name || '\' END)::character varying(32767) AS here,
       (e.name)::text AS entry_name,
       (CASE WHEN e.drive THEN '磁碟' WHEN e.dir THEN '資料夾' ELSE '檔案' END)::character varying(3) AS kind_text,
       (CASE WHEN e.dir OR e.drive THEN 0 ELSE 1 END)::integer AS kind_sort,
       (CASE WHEN e.dir OR e.drive THEN '打開' || e.name ELSE e.name END)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (row_number() OVER (ORDER BY CASE WHEN e.dir OR e.drive THEN 0 ELSE 1 END, lower(e.name) COLLATE vncscp.vncscp_name, e.at))::bigint AS sort
  FROM entry AS e CROSS JOIN peek AS b
UNION ALL
SELECT ('keep')::character varying(7) AS type,
       (h.id)::integer AS id,
       (NULL)::character varying(32767) AS local_path,
       (NULL)::character varying(32767) AS folder_text,
       (NULL)::text AS source_text,
       (NULL)::integer AS file_count,
       (NULL)::bigint AS file_bytes,
       (NULL)::character varying(32767) AS file_name,
       (NULL)::text AS file_label,
       (NULL)::character varying(24) AS size_text,
       (NULL)::bigint AS size_sort,
       (NULL)::character varying(16) AS mtime_text,
       (NULL)::timestamp with time zone AS mtime_sort,
       (NULL)::character varying(50) AS name,
       (NULL)::character varying(51) AS title,
       (NULL)::character varying(51) AS address,
       (NULL)::character varying(45) AS ip,
       (NULL)::integer AS port,
       (NULL)::character varying(64) AS addr_sort,
       (NULL)::character varying(32767) AS remote_path,
       (NULL)::character varying(32767) AS path_title,
       (NULL)::boolean AS path_bad,
       (NULL)::character varying(32767) AS start_dir,
       (NULL)::character varying(32767) AS send_root,
       (NULL)::text[] AS send_dirs,
       (NULL)::character varying(32) AS copy_text,
       (NULL)::text AS copy_title,
       (NULL)::bigint AS copy_sort,
       (NULL)::character varying(6) AS copy_ink,
       (NULL)::text AS state_text,
       (NULL)::text AS state_title,
       (NULL)::character varying(9) AS state_ink,
       (NULL)::bigint AS state_sort,
       (NULL)::boolean AS picked,
       (NULL)::text AS stop_title,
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
       (NULL)::integer AS machine_count,
       (NULL)::boolean AS has_machines,
       (NULL)::boolean AS no_machines,
       (NULL)::integer AS checked_count,
       (NULL)::integer AS hidden_count,
       (NULL)::boolean AS hidden_on,
       (NULL)::integer AS one_id,
       (NULL)::boolean AS one_on,
       (NULL)::text AS why_text,
       (NULL)::boolean AS can_test,
       (NULL)::boolean AS can_send,
       (NULL)::text AS send_note,
       (NULL)::boolean AS send_danger,
       (NULL)::text AS lock_text,
       (NULL)::integer AS last_count,
       (NULL)::text AS last_title,
       (NULL)::integer[] AS last_ids,
       (NULL)::boolean AS has_last,
       (NULL)::text AS batch_text,
       (NULL)::boolean AS batch_ok,
       (NULL)::text AS batch_log,
       (NULL)::text AS run_text,
       (NULL)::bigint AS run_done,
       (NULL)::text AS run_total_kb,
       (NULL)::text AS run_at,
       (NULL)::text AS path_fault,
       (NULL)::text AS path_note,
       (NULL)::character varying(32767) AS path_value,
       (NULL)::boolean AS path_changed,
       (NULL)::integer AS log_count,
       (NULL)::text AS none_text,
       (NULL)::boolean AS add_closed,
       (NULL)::boolean AS first_use,
       (NULL)::integer AS browse_first,
       (NULL)::text AS add_fault,
       (NULL)::character varying(4) AS add_field,
       (NULL)::character varying(50) AS add_name,
       (NULL)::character varying(45) AS add_ip,
       (NULL)::integer AS add_port,
       (NULL)::text AS add_done,
       (NULL)::text AS add_title,
       (NULL)::boolean AS add_changed,
       (NULL)::character varying(32767) AS here,
       (NULL)::text AS entry_name,
       (NULL)::character varying(3) AS kind_text,
       (NULL)::integer AS kind_sort,
       (NULL)::text AS entry_tip,
       (NULL)::text AS browse_none,
       (NULL)::text AS browse_note,
       (NULL)::boolean AS browse_bad,
       (NULL)::boolean AS same_path,
       (NULL)::boolean AS away,
       (NULL)::boolean AS mono,
       (NULL)::text AS fault_title,
       (NULL)::text AS name_fault,
       (NULL)::text AS name_line,
       (NULL)::boolean AS name_bad,
       (NULL)::text AS count_text,
       (NULL)::boolean AS reload_off,
       (NULL)::boolean AS new_off,
       (NULL)::boolean AS use_off,
       (NULL)::text AS browse_log,
       (h.id)::bigint AS sort
  FROM held AS h
 ORDER BY type, sort;

-- 照呼叫的帳號（helix_app）看 vncscp 的列級安全：PostgreSQL 15 起才有 security_invoker，init.sql 照版本設 :invoker
\if :invoker
ALTER VIEW vncscp.vw_vncscp SET (security_invoker = true);
\endif

COMMENT ON VIEW vncscp.vw_vncscp IS 'VNCSCP 主畫面：一種列一個 type（source、file、machine、event、pick、cause、arrival、summary、browse、crumb、entry、reason、keep），畫面上的值由 Store 在同一個交易裡以 set_config(''vncscp.ask'', JSON, true) 交進來；每一格的字、照每一欄排用的值、能不能按、篩選與計數都在這裡算好，先後照 type、sort';

COMMENT ON COLUMN vncscp.vw_vncscp.type IS 'source＝現在的來源；file＝那一次讀到的一個檔；machine＝一台機台；event＝一次送出或測試；pick＝右邊選到的那一筆；cause＝它的一條可能原因；arrival＝它是送出時的一個檔；summary＝總數、勾選、能不能送與測、上次送的、最後一批與正在跑的那一批、正在改的遠端路徑、新增機台那一列；browse＝機台上的資料夾正在看的那一個；crumb＝它的位置的一段；entry＝它裡面的一項；reason＝它沒成功的一條可能原因；keep＝封存先不帶走的一列 start／send／test／put';

COMMENT ON COLUMN vncscp.vw_vncscp.id IS '[source] 最後一次讀來源（scan）的流水號，還沒讀過是空值；[file][arrival] file 那一列的流水號；[machine][browse] 機台的編號；[event][pick] send／test 那一列的流水號；[cause][reason] 第幾條（從 1 起算）；[entry][crumb] 第幾項、第幾段；[keep] 先留在資料庫的那一列 start／send／test／put 的流水號';

COMMENT ON COLUMN vncscp.vw_vncscp.local_path IS '[source] 讀的來源資料夾，挑檔案的是空值；[file] 本機完整路徑';

COMMENT ON COLUMN vncscp.vw_vncscp.folder_text IS '[source] 來源那一行寫的資料夾；挑檔案或還沒選是破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.source_text IS '[source] 來源那一行：N 個檔 · X KB · 最新 時刻；沒有檔是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.file_count IS '[source] 現在的來源有幾個檔';

COMMENT ON COLUMN vncscp.vw_vncscp.file_bytes IS '[source] 現在的來源一共幾位元組';

COMMENT ON COLUMN vncscp.vw_vncscp.file_name IS '[file][arrival] 送到遠端資料夾底下的相對路徑（滑過看全文）';

COMMENT ON COLUMN vncscp.vw_vncscp.file_label IS '[file] 檔名那一格的字：超過 44 個字從中間截；[arrival] 超過 60 個字從中間截（vncscp.vncscp_mid）';

COMMENT ON COLUMN vncscp.vw_vncscp.size_text IS '[file][arrival][entry] 大小：一律寫 KB（一位小數、千分位）；[entry] 磁碟、資料夾是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.size_sort IS '[file][arrival][entry] 照大小排用的值：位元組';

COMMENT ON COLUMN vncscp.vw_vncscp.mtime_text IS '[file][entry] 修改時間，寫法同 vncscp.vncscp_when；[entry] 磁碟是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.mtime_sort IS '[file][entry] 照修改時間排用的值';

COMMENT ON COLUMN vncscp.vw_vncscp.name IS '[machine] 機台名稱，最後一次改的；沒填是空值（編輯時帶回新增那一列）';

COMMENT ON COLUMN vncscp.vw_vncscp.title IS '[machine][browse] 認這一台的字：名稱，沒填寫 IP:Port；[browse] 那一台不在清單裡是破折號；[cause] 那一筆的機台（看機台上的這個資料夾記進日誌用）';

COMMENT ON COLUMN vncscp.vw_vncscp.address IS '[machine][browse] IP:Port；[browse] 那一台不在清單裡是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.ip IS '[machine] IP：連線用、編輯時帶回';

COMMENT ON COLUMN vncscp.vw_vncscp.port IS '[machine] UltraVNC 的 Port：連線用、編輯時帶回';

COMMENT ON COLUMN vncscp.vw_vncscp.addr_sort IS '[machine] 照位址排用的值：IP 每一段補到 3 位、Port 補到 5 位';

COMMENT ON COLUMN vncscp.vw_vncscp.remote_path IS '[machine] 遠端路徑那一格的字：這一台的遠端路徑剛被擋下（ask.path_machine）是打的那一個，不然是現在的，沒填是空字串；[browse] 現在的遠端路徑';

COMMENT ON COLUMN vncscp.vw_vncscp.path_title IS '[machine] 遠端路徑那一格滑過看到的字；沒填寫還沒填遠端路徑';

COMMENT ON COLUMN vncscp.vw_vncscp.path_bad IS '[machine] 這一台的遠端路徑剛被擋下：格子留著打的字、框線轉紅；[summary] 正在改的遠端路徑被擋下（表格正上方那一句寫紅字）';

COMMENT ON COLUMN vncscp.vw_vncscp.start_dir IS '[machine] 瀏覽這一台從哪一個資料夾開始：遠端路徑填了而且寫法對就是它（以 \ 結尾），不然是空字串（磁碟清單）';

COMMENT ON COLUMN vncscp.vw_vncscp.send_root IS '[machine] 送到哪一個資料夾：遠端路徑去掉結尾的 \ 或 / 再補一個 \';

COMMENT ON COLUMN vncscp.vw_vncscp.send_dirs IS '[machine] 給了編號（ask.ids）時，送之前要先建的每一個資料夾：遠端資料夾本身與每一個檔所在的每一層，從淺到深，同一個不分大小寫只建一次；沒給編號是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.copy_text IS '[machine] 機台上的檔案：送到一半停了或有檔建不出寫「不完整 · 送到的/一共 個檔」；填了路徑、這個位置還沒送達過寫還沒送過；不然是機台那份跟本機這份比（跟本機一樣、比本機舊／新 多久）；比不出來是破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.copy_title IS '[machine] 機台上的檔案那一格滑過看到的字：機台那份的修改時間與上次送達的時刻';

COMMENT ON COLUMN vncscp.vw_vncscp.copy_sort IS '[machine] 照機台上的檔案排用的值：不完整排最前；其餘是機台那份的修改時間（毫秒）取負，新的在前；沒有是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.copy_ink IS '[machine] 機台上的檔案的字色（平台的顏色名稱）：Danger 紅（不完整）；空值照列的字色';

COMMENT ON COLUMN vncscp.vw_vncscp.state_text IS '[machine] 狀態（沒在送或測時）：上次沒成功的那一句短句（vncscp.vncscp_note）；不然是已連線 · 毫秒 · 那一刻（vncscp.vncscp_at，寫死的時刻、不會自己跳）；都沒有是破折號；[arrival] 這個檔：送到了、建不出、送到一半 · N%、沒送';

COMMENT ON COLUMN vncscp.vw_vncscp.state_title IS '[machine] 狀態那一格滑過看到的字：上次沒成功的寫那一刻（vncscp.vncscp_at）與那一句，其餘同 state_text';

COMMENT ON COLUMN vncscp.vw_vncscp.state_ink IS '[machine] 狀態的字色（平台的顏色名稱）：Danger 紅（出錯、送到一半停了）；TextMuted 灰（還沒開始送就取消）；[arrival] Danger 紅（建不出、送到一半）、TextMuted 灰（沒送）；空值照列的字色';

COMMENT ON COLUMN vncscp.vw_vncscp.state_sort IS '[machine] 照狀態排用的值：上次出錯排最後，其餘照最後一次成功的毫秒；沒成功過是空值；[arrival] 有問題的在前：建不出 0、送到一半 1、沒送 2、送到了 3';

COMMENT ON COLUMN vncscp.vw_vncscp.picked IS '[machine] 畫面上勾了這一台（ask.picked 裡有它）';

COMMENT ON COLUMN vncscp.vw_vncscp.stop_title IS '[machine] 取消那一欄滑過看到的字：取消＋這一台（名稱，沒填寫 IP:Port）；只在那一台正在送或測時顯示';

COMMENT ON COLUMN vncscp.vw_vncscp.at_text IS '[event][pick] 結束的時刻 YYYY-MM-DD HH24:MI:SS';

COMMENT ON COLUMN vncscp.vw_vncscp.at_sort IS '[event][pick] 照時間排用的值：結束的時刻';

COMMENT ON COLUMN vncscp.vw_vncscp.machine_title IS '[event][pick] 哪一台：名稱，沒填寫 IP:Port（移除了的也寫得出）';

COMMENT ON COLUMN vncscp.vw_vncscp.action_text IS '[event][pick] 送出或測試連線';

COMMENT ON COLUMN vncscp.vw_vncscp.what_text IS '[event][pick] 內容：送出寫 N 個檔 · X KB → 遠端路徑；測試寫那一次連的 IP:Port';

COMMENT ON COLUMN vncscp.vw_vncscp.took_text IS '[event][pick] 耗時，一律寫秒（一位小數）：測試成功是登入花的時間，其餘是開始到結束';

COMMENT ON COLUMN vncscp.vw_vncscp.took_sort IS '[event][pick] 照耗時排用的值：毫秒';

COMMENT ON COLUMN vncscp.vw_vncscp.note_text IS '[event][pick] 結果：成功，或沒成功的那一句短句（vncscp.vncscp_note）；右邊選到的那一筆也寫這一句（不截斷）';

COMMENT ON COLUMN vncscp.vw_vncscp.note_ink IS '[event][pick] 結果的字色（平台的顏色名稱）：Danger 紅（出錯、送到一半停了、有檔建不出）；空值照列的字色';

COMMENT ON COLUMN vncscp.vw_vncscp.result_ink IS '[pick] 右邊那一句的字色：Danger 紅（出錯）、TextMuted 灰（沒出錯的沒成功，例：還沒動到檔就取消）；成功是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.machine_id IS '[cause] 「看機台上的這個資料夾」打開哪一台（那一筆的機台還在清單裡才有）';

COMMENT ON COLUMN vncscp.vw_vncscp.machine_text IS '[pick] 右邊的機台：名稱（IP:Port）';

COMMENT ON COLUMN vncscp.vw_vncscp.reply_text IS '[pick][browse] 收到的回覆：照原文（Windows 的錯誤訊息、UltraVNC 給的原因字或代碼）；UltraVNC 只回一句的寫那一句（建不出檔案、UltraVNC 拒絕登入、列不出這個資料夾）；沒有回覆是破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.reply_from IS '[pick][browse] 那個回覆是誰回的、有沒有說原因（例：Windows 回報的原文、UltraVNC 只回這一句，沒有說原因）；沒有回覆是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.from_on IS '[pick] 有寫那個回覆是誰回的';

COMMENT ON COLUMN vncscp.vw_vncscp.no_causes IS '[pick] 沒有可能的原因（原因確定的，例：成功、取消）：那一格寫破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.file_sum IS '[pick] 每個檔：送到 N/M · 建不出 K · 送到一半 H · 沒送 L（有才寫）；測試連線是破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.event_copy IS '[pick] 按複製時放進剪貼簿的字：結果、時間、機台、動作、內容、耗時、收到的回覆、可能的原因、每個檔，一行一欄「欄名：值」';

COMMENT ON COLUMN vncscp.vw_vncscp.cause_text IS '[cause][reason] 那一條可能的原因，照可能性排；資料看得出的寫在那一條後面（例：建不出的 N 個都是中文檔名）';

COMMENT ON COLUMN vncscp.vw_vncscp.look_path IS '[cause] 「機台上沒有 X」那一條的 X（以 \ 結尾）：旁邊「看機台上的這個資料夾」打開它；其他條是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.look_on IS '[cause] 這一條後面有「看機台上的這個資料夾」：是「機台上沒有 X」那一條，而且那一台還在清單裡';

COMMENT ON COLUMN vncscp.vw_vncscp.machine_count IS '[summary] 現在有幾台（不管搜尋）';

COMMENT ON COLUMN vncscp.vw_vncscp.has_machines IS '[summary] 有機台：顯示搜尋與機台表';

COMMENT ON COLUMN vncscp.vw_vncscp.no_machines IS '[summary] 還沒有機台';

COMMENT ON COLUMN vncscp.vw_vncscp.checked_count IS '[summary] 勾了幾台（含被搜尋藏起來的）';

COMMENT ON COLUMN vncscp.vw_vncscp.hidden_count IS '[summary] 勾了、但被搜尋藏起來的有幾台';

COMMENT ON COLUMN vncscp.vw_vncscp.hidden_on IS '[summary] 有勾了但被搜尋藏起來的：工具列寫「搜尋外還勾了 N 台」';

COMMENT ON COLUMN vncscp.vw_vncscp.one_id IS '[summary] 只勾了一台時是那一台的編號；不然是 0';

COMMENT ON COLUMN vncscp.vw_vncscp.one_on IS '[summary] 只勾了一台、沒在問要不要移除（ask.removing）：工具列多「編輯…」「移除」';

COMMENT ON COLUMN vncscp.vw_vncscp.why_text IS '[summary] 不能送的原因，以頓號隔開：還沒選來源、還沒有機台、還沒勾機台、X 還沒填遠端路徑、X 等 N 台還沒填遠端路徑；能送是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.can_test IS '[summary] 測試連線按得下去：沒在送也沒在測（ask.mode），而且勾了機台';

COMMENT ON COLUMN vncscp.vw_vncscp.can_send IS '[summary] 送到勾選的按得下去：沒在送也沒在測，而且沒有不能送的原因';

COMMENT ON COLUMN vncscp.vw_vncscp.send_note IS '[summary] 送出鈕前面那一句：不能送的原因；能送時，最後一批是送出、沒按全部取消就寫送完：N 台成功、M 台失敗、K 台取消；都沒有是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.send_danger IS '[summary] 能送而且最後一批有失敗的：送出鈕前面那一句寫紅字';

COMMENT ON COLUMN vncscp.vw_vncscp.lock_text IS '[summary] 正在送或測時不能改機台的原因：傳送中…、測試連線中…，完成或取消後才能改；沒在跑是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.last_count IS '[summary] 上次送的那一批現在還有幾台；沒送過是 0';

COMMENT ON COLUMN vncscp.vw_vncscp.last_title IS '[summary] 上次送的那幾台（名稱，沒填寫 IP:Port），照登錄的先後、以頓號隔開';

COMMENT ON COLUMN vncscp.vw_vncscp.last_ids IS '[summary] 上次送的那幾台的編號';

COMMENT ON COLUMN vncscp.vw_vncscp.has_last IS '[summary] 有上次送的：顯示改勾上次送的';

COMMENT ON COLUMN vncscp.vw_vncscp.batch_text IS '[summary] 最後一批（送出或測試）的結果：N 台成功、M 台失敗、K 台取消；沒有是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.batch_ok IS '[summary] 最後一批每一台都成功';

COMMENT ON COLUMN vncscp.vw_vncscp.batch_log IS '[summary] 最後一批沒全部成功時記進日誌的原因：第一行同 batch_text，接著沒成功的每一台一行（機台名稱 IP:Port · 停在「哪一步」：沒成功的那一句 · 那一句沒寫到的對象或原文 · 收到的回覆（結束的代碼）），照結束的先後';

COMMENT ON COLUMN vncscp.vw_vncscp.run_text IS '[summary] 正在跑的那一批（ask.run）那一行的前半：完成 N/M 台（M 是開始了的台數），有才寫 · 失敗 K 台 · 取消 J 台；沒給是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.run_done IS '[summary] 正在跑的那一批已經送成功的那幾台一共送了幾位元組（還在送的那幾台由畫面照進度加上去）';

COMMENT ON COLUMN vncscp.vw_vncscp.run_total_kb IS '[summary] 正在跑的那一批一共要送多少，寫成 KB（vncscp.vncscp_kb）；測試連線是 0.0';

COMMENT ON COLUMN vncscp.vw_vncscp.run_at IS '[summary] 正在跑的那一批那一行的後半：HH24:MI 送出（第一台開始的時刻，寫死的、不跳秒）';

COMMENT ON COLUMN vncscp.vw_vncscp.path_fault IS '[summary] 正在改的遠端路徑（ask.path）為什麼不能存（vncscp.vncscp_path_fault）；能存或空的是空值；[browse] 正在看的這個資料夾為什麼設不成遠端路徑';

COMMENT ON COLUMN vncscp.vw_vncscp.path_note IS '[summary] 正在改的遠端路徑不能存時，表格正上方那一句：名稱的遠端路徑沒存：原因（ask.path_machine 那一台）；能存、沒給哪一台是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.path_value IS '[summary] 正在改的遠端路徑要存成什麼：去掉前後空白，清空了是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.path_changed IS '[summary] 正在改的遠端路徑跟那一台（ask.path_machine）現在的不一樣：要記一列 path';

COMMENT ON COLUMN vncscp.vw_vncscp.log_count IS '[summary] 符合搜尋與日期的送出與測試有幾筆（最近送出與測試分頁上的數字）';

COMMENT ON COLUMN vncscp.vw_vncscp.none_text IS '[summary] 最近送出與測試沒有列時那一行：一筆都沒有（含封存列，不管搜尋與日期）寫還沒有送出或測試過，不然寫沒有符合的紀錄';

COMMENT ON COLUMN vncscp.vw_vncscp.add_closed IS '[summary] 新增機台那一列收著（ask.open）而且有機台：顯示「新增機台」那一條';

COMMENT ON COLUMN vncscp.vw_vncscp.first_use IS '[summary] 新增機台那一列收著而且還沒有機台：顯示第一次使用的說明';

COMMENT ON COLUMN vncscp.vw_vncscp.browse_first IS '[summary] 還沒看過任何一台時瀏覽哪一台：第一台勾選的，沒勾就第一台（照登錄的先後）；沒有機台是 0';

COMMENT ON COLUMN vncscp.vw_vncscp.add_fault IS '[summary] 新增機台那一列打的字（ask.add）為什麼存不成，照順序只寫第一條：（編輯時）正在送或測、找不到這一台；先填 IP、先填 Port、Port 不能用、同一個 IP:Port 已經在清單裡（有名稱寫在括號裡）；能存是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.add_field IS '[summary] 存不成時游標要放回去的那一格：ip、port；跟格子無關或能存是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.add_name IS '[summary] 新增機台那一列要存的名稱：去掉前後空白，沒填是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.add_ip IS '[summary] 新增機台那一列要存的 IP：去掉前後空白';

COMMENT ON COLUMN vncscp.vw_vncscp.add_port IS '[summary] 新增機台那一列要存的 Port；不是 1 到 65535 的數字是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.add_done IS '[summary] 加入了的那一句：已加入並勾選 名稱（IP:Port），沒填名稱寫已加入並勾選 IP:Port';

COMMENT ON COLUMN vncscp.vw_vncscp.add_title IS '[summary] 存好的那一台怎麼認：名稱，沒填寫 IP:Port';

COMMENT ON COLUMN vncscp.vw_vncscp.add_changed IS '[summary] 編輯的那一台（ask.add.id）名稱、IP、Port 跟現在的不一樣：要記一列 edit；新增是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.here IS '[browse] 正在看的資料夾（以 \ 結尾）；磁碟清單是空字串；[crumb] 按這一段到哪裡；[entry] 按資料夾、磁碟的名稱進到哪裡，檔案是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.entry_name IS '[entry] 名稱（磁碟寫 C:\）；[crumb] 這一段寫的字：磁碟、C:\、Users…';

COMMENT ON COLUMN vncscp.vw_vncscp.kind_text IS '[entry] 種類：磁碟、資料夾、檔案';

COMMENT ON COLUMN vncscp.vw_vncscp.kind_sort IS '[entry] 照種類排用的值：磁碟、資料夾 0，檔案 1';

COMMENT ON COLUMN vncscp.vw_vncscp.entry_tip IS '[entry] 名稱那一格滑過看到的字：磁碟、資料夾寫打開＋名稱，檔案寫名稱';

COMMENT ON COLUMN vncscp.vw_vncscp.browse_none IS '[browse] 清單沒有列時那一行：正在連線 IP:Port、正在讀取 路徑（或磁碟清單）、這個資料夾是空的；其他是破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.browse_note IS '[browse] 位置右邊那一句：X 設不成遠端路徑：原因（紅字），或 名稱的遠端路徑就是這裡；都不是是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.browse_bad IS '[browse] 位置右邊那一句是設不成的原因（紅字）';

COMMENT ON COLUMN vncscp.vw_vncscp.same_path IS '[browse] 正在看的資料夾就是那一台現在的遠端路徑；[crumb] 這一段就是正在看的資料夾（寫粗體、不能按）';

COMMENT ON COLUMN vncscp.vw_vncscp.away IS '[crumb] 這一段不是正在看的資料夾：寫成連結';

COMMENT ON COLUMN vncscp.vw_vncscp.mono IS '[crumb] 路徑的段（用等寬字、前面有分隔的 ›）；「磁碟」那一段是 false';

COMMENT ON COLUMN vncscp.vw_vncscp.fault_title IS '[browse] 列不出、連不上、建不出資料夾時紅色橫幅的第一行（連不上 IP:Port、UltraVNC 拒絕登入 IP:Port、列不出 路徑、建不出 路徑）；沒出錯是空字串';

COMMENT ON COLUMN vncscp.vw_vncscp.name_fault IS '[browse] 新增資料夾那一格的名稱為什麼不能建：先填名稱、名稱不能有…、X 已經有 Y；能建是空值';

COMMENT ON COLUMN vncscp.vw_vncscp.name_line IS '[browse] 新增資料夾那一列底下那一行：按過建立而且名稱不能建時是原因（紅字），平常是名稱不能有的字';

COMMENT ON COLUMN vncscp.vw_vncscp.name_bad IS '[browse] 按過建立而且名稱不能建：那一行紅字、那一格紅框';

COMMENT ON COLUMN vncscp.vw_vncscp.count_text IS '[browse] 分頁上的數字：讀到了的這個資料夾有幾項；還沒讀到寫破折號';

COMMENT ON COLUMN vncscp.vw_vncscp.reload_off IS '[browse] 重新整理按不下去：正在連線或讀取';

COMMENT ON COLUMN vncscp.vw_vncscp.new_off IS '[browse] 新增資料夾…按不下去：還沒讀到、在磁碟清單、那一台正在送或測（ask.running）';

COMMENT ON COLUMN vncscp.vw_vncscp.use_off IS '[browse] 設成遠端路徑按不下去：還沒讀到、在磁碟清單、這裡設不成、那一台正在送或測、正在送或測（ask.mode）、已經就是它的遠端路徑';

COMMENT ON COLUMN vncscp.vw_vncscp.browse_log IS '[browse] 看不了、建不出時記進日誌的原因：機台名稱（IP:Port）資料夾：結束的代碼 · 原文或對象 · 收到的回覆（有才寫）';

COMMENT ON COLUMN vncscp.vw_vncscp.sort IS '每一種列各自的先後：[file] 新的在前、再照檔名；[machine] 照登錄的先後；[event] 新的在前；[cause][reason] 照可能性；[arrival] 有問題的在前、再照檔名；[crumb] 從磁碟起；[entry] 磁碟、資料夾在前，再照名稱（名稱裡的數字照數值比，vncscp.vncscp_name）；[keep] 照流水號';

-- 程式帳號（helix_app）讀這一支
GRANT SELECT ON vncscp.vw_vncscp TO helix_app;
