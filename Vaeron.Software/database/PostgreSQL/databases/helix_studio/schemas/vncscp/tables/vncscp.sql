-- VNCSCP：把建置好的檔案透過各台 UltraVNC 的檔案傳輸送到機台；只記發生過的事，一件事一列，一列是什麼由 type 決定
-- 只新增不改：機台改一次就多一列 edit、移除是一列 remove、遠端路徑換一次是一列 path；現在是什麼樣子由 vw_vncscp 從這些紀錄算
-- 一台開始送或測寫一列 start，送完或測完寫一列 send／test，送出的每一個檔試過就寫一列 put（送到了、建不出、送到一半）：最近送出與測試照它列；機台現在的狀態、機台上的檔案、上次送的是哪一批、正在送的那一批完成幾台也照它算
-- 用到的那幾列由 vw_vncscp 的 keep 列列出，封存先不帶走，其餘過完的月份封存成檔
CREATE TABLE vncscp.vncscp (
    id           serial PRIMARY KEY,
    type         character varying(7) NOT NULL,
    folder       character varying(32767),
    scan_id      integer,
    local_path   character varying(32767),
    relative     character varying(32767),
    bytes        bigint,
    mtime        timestamp with time zone,
    name         character varying(50),
    ip           character varying(45),
    port         integer,
    machine_id   integer,
    remote_path  character varying(32767),
    batch        uuid,
    started_at   timestamp with time zone,
    connected_ms integer,
    sent_bytes   bigint,
    outcome      character varying(13),
    step         character varying(9),
    detail       text,
    reply        text,
    account_id   integer,
    created_at   timestamp with time zone NOT NULL DEFAULT now(),
    updated_at   timestamp with time zone NOT NULL DEFAULT now()
);

-- 一次讀到的檔照它是哪一次讀到的找；一台的改、換密碼、移除、路徑、每一次送出與測試照那一台找
CREATE INDEX vncscp_scan ON vncscp.vncscp (scan_id) WHERE type = 'file';

CREATE INDEX vncscp_of_machine ON vncscp.vncscp (machine_id, id) WHERE type IN ('edit', 'secret', 'remove', 'path', 'send', 'test');

-- 一次送出的每一個檔照那一批、那一台找
CREATE INDEX vncscp_put ON vncscp.vncscp (batch, machine_id) WHERE type = 'put';

-- 同一批的同一台只能開始一次、結束一次：寫不進 start 的那一支就不送不測；正在送的那一批完成幾台照這兩種列對
CREATE UNIQUE INDEX vncscp_start ON vncscp.vncscp (batch, machine_id) WHERE type = 'start';

CREATE UNIQUE INDEX vncscp_result ON vncscp.vncscp (batch, machine_id) WHERE type IN ('send', 'test');

COMMENT ON TABLE vncscp.vncscp IS 'VNCSCP：scan 讀一次來源、file 那一次讀到的一個檔、machine 登錄一台機台、edit 改一次一台的名稱 IP Port、secret 換一次一台的 VNC 密碼、remove 移除一台、path 換一次一台的遠端路徑、start 開始送或測一台、send 送一台結束、put 那一次送的一個檔（試過才有；沒送的檔沒有這一列）、test 測一台結束；只新增不改，VNC 密碼不在這裡，用 Windows 的 DPAPI 加密存在這台電腦的平台保險箱（machine:{id}）';

COMMENT ON COLUMN vncscp.vncscp.id IS '流水號；machine 那一列的 id 就是那一台機台的編號';

COMMENT ON COLUMN vncscp.vncscp.type IS 'scan＝讀一次來源；file＝那一次讀到的一個檔；machine＝登錄一台機台；edit＝改一次名稱、IP、Port；secret＝換一次 VNC 密碼；remove＝移除一台；path＝換一次遠端路徑；start＝開始送或測一台；send＝送一台結束；put＝那一次送出試過的一個檔；test＝測一台結束';

COMMENT ON COLUMN vncscp.vncscp.folder IS '[scan] 讀的來源資料夾，以 \ 結尾；挑檔案的那一次是空值';

COMMENT ON COLUMN vncscp.vncscp.scan_id IS '[file] 哪一次讀到的（scan 那一列的 id）；[send] 送的是哪一次讀到的檔';

COMMENT ON COLUMN vncscp.vncscp.local_path IS '[file] 本機完整路徑';

COMMENT ON COLUMN vncscp.vncscp.relative IS '[put] 那一個檔的相對路徑（同 file 的 relative）；[file] 送到遠端資料夾底下的相對路徑：選資料夾是從那個資料夾本身起的路徑（第一層是資料夾名稱，含子資料夾；選的是磁碟機根目錄就從它底下起），挑檔案是檔名';

COMMENT ON COLUMN vncscp.vncscp.bytes IS '[file][put] 那一個檔的大小（位元組）；[start] 這一台要送的位元組（來源的每個檔加起來；測試是空值）';

COMMENT ON COLUMN vncscp.vncscp.mtime IS '[file] 讀到的那一刻的修改時間';

COMMENT ON COLUMN vncscp.vncscp.name IS '[machine][edit] 機台名稱；沒填是空值；新增機台的輸入框 MaxLength 也是 50';

COMMENT ON COLUMN vncscp.vncscp.ip IS '[machine][edit] 機台的 IP；[send][test] 那一次連的 IP；IPv6 文字最長 45';

COMMENT ON COLUMN vncscp.vncscp.port IS '[machine][edit] 機台上 UltraVNC 的 Port；[send][test] 那一次連的 Port';

COMMENT ON COLUMN vncscp.vncscp.machine_id IS '[edit][secret][remove][path][start][send][put][test] 哪一台（machine 那一列的 id）';

COMMENT ON COLUMN vncscp.vncscp.remote_path IS '[path] 換成的遠端路徑，清空是空值；[send] 這一次送到哪裡';

COMMENT ON COLUMN vncscp.vncscp.batch IS '[start][send][test] 同一次按「送到勾選的」或「測試連線」的那一批；[put] 那個檔是哪一批送的（同一批同一台只有一列 start、一列 send 或 test，put 照 batch 與 machine_id 對到它）';

COMMENT ON COLUMN vncscp.vncscp.started_at IS '[send][test] 這一台開始連線的時刻；結束的時刻是 created_at';

COMMENT ON COLUMN vncscp.vncscp.connected_ms IS '[send][test] 從開始連線到登入成功花了幾毫秒；沒登入成功是空值';

COMMENT ON COLUMN vncscp.vncscp.sent_bytes IS '[send] 實際送到的位元組（每個檔加起來）；[put] 這個檔送到了幾個位元組';

COMMENT ON COLUMN vncscp.vncscp.outcome IS '[put] 這個檔：ok 送到了；cannot-create 機台建不出（跳過它，其他照送）；cut 送到一半停了（取消或斷線）；[send][test] 怎麼結束的：ok 成功；cancelled 按了那一台的取消；stopped 按了全部取消；unreachable 連不上（Windows 回報連線逾時）；refused 連不上（系統給的其他原因）；rejected UltraVNC 拒絕連線；no-vnc-auth 不接受 VNC 密碼；password VNC 密碼不對；closed 機台把連線關了；stalled 等一步等太久；write-stalled 機台遲遲不收下；aborted 機台中止傳輸；refused-file 機台不收那個檔；cannot-create 有檔建不出（那幾個跳過、其他照送，detail 是第一個建不出的）；odd-encoding 看不懂的畫面編碼；odd-message 看不懂的訊息；error 其他錯誤（系統給的原因）';

COMMENT ON COLUMN vncscp.vncscp.step IS '[send][test] 停在哪一步：version 版本、auth 驗證方式、challenge 密碼挑戰、result 登入結果、session 工作階段、mkdir 建資料夾、offer 問要不要收檔、send 送檔內容；closed、stalled、aborted、refused-file、cannot-create 才有，其他結束是空值';

COMMENT ON COLUMN vncscp.vncscp.detail IS '[send][test] 跟著那個結束的原文或對象，照實存：系統、.NET 或機台給的原因原文，驗證方式代碼、訊息代碼，或出事的那個資料夾、檔案；沒有是空值';

COMMENT ON COLUMN vncscp.vncscp.reply IS '[send][test][put] 收到的回覆原文，照實存：Windows 回報的錯誤訊息（含錯誤代碼）、UltraVNC 給的原因字、UltraVNC 建不出檔時回的那個檔名；沒有回覆（例：等太久、取消）是空值';

COMMENT ON COLUMN vncscp.vncscp.account_id IS '這一列屬於哪一個帳號（列級安全照它）；HelixStudio 是一台電腦一份，不分帳號，一律是空值：每一個連上的程式都看得到';

COMMENT ON COLUMN vncscp.vncscp.created_at IS '這一列建立的時刻，也就是那件事發生的時刻';

COMMENT ON COLUMN vncscp.vncscp.updated_at IS '這一列最後修改的時刻；只新增不改，所以跟 created_at 一樣';

-- 列級安全：空值的列誰都看得到；有帳號的列只有那個帳號看得到（程式每一次連上先 set_config('app.account_id', '', false)）
ALTER TABLE vncscp.vncscp ENABLE ROW LEVEL SECURITY;
CREATE POLICY see ON vncscp.vncscp USING (account_id IS NULL OR account_id = NULLIF(current_setting('app.account_id', true), '')::integer);

-- 程式帳號（helix_app）讀寫這張表；封存寫好一個月時 archive 的觸發器經 vncscp.vncscp_archive_remove 以它的身分移掉寫進檔的列
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE vncscp.vncscp TO helix_app;
GRANT USAGE, SELECT ON SEQUENCE vncscp.vncscp_id_seq TO helix_app;
