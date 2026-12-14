-- VNCSCP：本機和機台之間透過各台 UltraVNC 的檔案傳輸上傳、下載檔案，並在機台上執行指令；只記發生過的事，一件事一列，一列是什麼由 type 決定
-- 只新增不改：機台改一次就多一列 edit、換一次 VNC 密碼是一列 secret、移除是一列 remove、遠端路徑換一次是一列 path；現在是什麼樣子由 vw_vncscp 從這些紀錄算
-- 一台開始上傳、下載或執行一行指令寫一列 start，結束寫一列 send／fetch／term；點一台機台連過去看它的資料夾，結束寫一列 link
-- 一次上傳或下載要傳的每一個檔開始前先寫一列 file，試過的每一個檔寫一列 put／get（傳到了、建不出、機台上沒有、傳到一半、略過）：紀錄、機台現在的狀態、上次傳的是哪一批、正在傳的那一批完成幾台都照它算
-- 現在的樣子還要用的那幾列由 vw_vncscp 的 keep 列列出，封存先不帶走，其餘過完的月份封存成檔
CREATE TABLE vncscp.vncscp (
    id           serial PRIMARY KEY,
    type         character varying(7) NOT NULL,
    folder       character varying(32767),
    local_path   character varying(32767),
    relative     character varying(32767),
    bytes        bigint,
    mtime        timestamp with time zone,
    name         character varying(50),
    ip           character varying(45),
    port         integer,
    machine_id   integer,
    remote_path  character varying(32767),
    command      text,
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

-- 一台的改、換密碼、移除、路徑、每一次上傳、下載、連線與指令照那一台找
CREATE INDEX vncscp_of_machine ON vncscp.vncscp (machine_id, id) WHERE type IN ('edit', 'secret', 'remove', 'path', 'send', 'fetch', 'link', 'term');

-- 一次傳送要傳的每一個檔、試過的每一個檔照那一批找
CREATE INDEX vncscp_file ON vncscp.vncscp (batch, machine_id) WHERE type IN ('file', 'put', 'get');

-- 同一批的同一台只能開始一次、結束一次：寫不進 start 的那一支就不做；正在傳的那一批完成幾台照這兩種列對
CREATE UNIQUE INDEX vncscp_start ON vncscp.vncscp (batch, machine_id) WHERE type = 'start';

CREATE UNIQUE INDEX vncscp_result ON vncscp.vncscp (batch, machine_id) WHERE type IN ('send', 'fetch', 'term');

COMMENT ON TABLE vncscp.vncscp IS 'VNCSCP：scan 換一次本機的資料夾、machine 登錄一台機台、edit 改一次一台的名稱 IP Port、secret 換一次一台的 VNC 密碼、remove 移除一台、path 換一次一台的遠端路徑、start 開始上傳或下載一台或開始一行指令、file 那一次傳送要傳的一個檔或資料夾、send 上傳一台結束、put 那一次上傳試過的一個檔、fetch 下載一台結束、get 那一次下載試過的一個檔、link 連線一次（看一台機台上的資料夾）、term 終端機的一行指令結束；只新增不改，VNC 密碼不在這裡，用 Windows 的 DPAPI 加密存在這台電腦的平台保險箱（machine:{id}）';

COMMENT ON COLUMN vncscp.vncscp.id IS '流水號；machine 那一列的 id 就是那一台機台的編號';

COMMENT ON COLUMN vncscp.vncscp.type IS 'scan＝換一次本機的資料夾；machine＝登錄一台機台；edit＝改一次名稱、IP、Port；secret＝換一次 VNC 密碼；remove＝移除一台；path＝換一次遠端路徑；start＝開始上傳或下載一台、開始一行指令；file＝那一次傳送要傳的一個檔或資料夾；send＝上傳一台結束；put＝那一次上傳試過的一個檔；fetch＝下載一台結束；get＝那一次下載試過的一個檔；link＝連線一次；term＝一行指令結束';

COMMENT ON COLUMN vncscp.vncscp.folder IS '[scan] 本機的資料夾，以 \ 結尾';

COMMENT ON COLUMN vncscp.vncscp.local_path IS '[file] 上傳時那一個檔在本機的完整路徑（下載是空值）；[fetch] 這一台下載的檔存到本機的哪一個資料夾，以 \ 結尾';

COMMENT ON COLUMN vncscp.vncscp.relative IS '[file][put][get] 那一個檔的相對路徑：從勾選的那一項起（勾的是檔案就是檔名，勾的是資料夾第一層是資料夾名稱，含子資料夾）';

COMMENT ON COLUMN vncscp.vncscp.bytes IS '[file][put][get] 那一個檔的大小（位元組）；file 是資料夾時是空值；[start] 這一台要傳的位元組（要傳的每個檔加起來；指令是空值）';

COMMENT ON COLUMN vncscp.vncscp.mtime IS '[file] 開始前讀到的修改時間';

COMMENT ON COLUMN vncscp.vncscp.name IS '[machine][edit] 機台名稱；沒填是空值；新增機台的輸入框 MaxLength 也是 50';

COMMENT ON COLUMN vncscp.vncscp.ip IS '[machine][edit] 機台的 IP；[send][fetch][link][term] 那一次連的 IP；IPv6 文字最長 45';

COMMENT ON COLUMN vncscp.vncscp.port IS '[machine][edit] 機台上 UltraVNC 的 Port；[send][fetch][link][term] 那一次連的 Port';

COMMENT ON COLUMN vncscp.vncscp.machine_id IS '[edit][secret][remove][path][start][send][put][fetch][get][link][term] 哪一台（machine 那一列的 id）；[file] 下載時是哪一台要傳的檔（每台機台上的檔不一樣），上傳是空值（那一批每一台傳的都是同一份）';

COMMENT ON COLUMN vncscp.vncscp.remote_path IS '[path] 換成的遠端路徑，清空是空值；[send] 這一次上傳到哪裡；[fetch] 這一次從機台上的哪一個資料夾下載；[link] 這一次看的是機台上的哪一個資料夾（磁碟清單是空值）；[term] 那一行指令在機台上的哪一個資料夾執行';

COMMENT ON COLUMN vncscp.vncscp.command IS '[term][start] 使用者打的那一行指令，照原樣';

COMMENT ON COLUMN vncscp.vncscp.batch IS '[start][file][send][put][fetch][get][term] 同一次按「上傳」或「下載」的那一批、或那一行指令（同一批同一台只有一列 start、一列 send／fetch／term；file、put、get 照 batch 與 machine_id 對到它）；[link] 空值';

COMMENT ON COLUMN vncscp.vncscp.started_at IS '[send][fetch][link][term] 這一台開始連線的時刻；結束的時刻是 created_at';

COMMENT ON COLUMN vncscp.vncscp.connected_ms IS '[send][fetch][link][term] 從開始連線到登入成功花了幾毫秒；沒登入成功是空值';

COMMENT ON COLUMN vncscp.vncscp.sent_bytes IS '[send][fetch] 實際傳到的位元組（每個檔加起來）；[put][get] 這個檔傳到了幾個位元組';

COMMENT ON COLUMN vncscp.vncscp.outcome IS '[secret] set 設了密碼；cleared 清成空的；[put][get] 這個檔：ok 傳到了；cannot-create 機台建不出（上傳）；missing 機台上沒有或開不了（下載）；aborted 機台中止；cannot-write 本機寫不進去（下載）；cut 傳到一半停了（取消或斷線）；skipped 本機已有同名的檔，使用者選略過（下載）；[send][fetch][link][term] 怎麼結束的：ok 成功；cancelled 按了那一台的取消或中斷了那一行指令；stopped 按了全部取消；unreachable 連不上（Windows 回報連線逾時）；refused 連不上（系統給的其他原因）；rejected UltraVNC 拒絕連線；no-vnc-auth 不接受 VNC 密碼；password VNC 密碼不對；closed 機台把連線關了；stalled 等一步等太久；write-stalled 機台遲遲不收下；aborted 機台中止傳輸；refused-file 機台不開放檔案傳輸或不收那個檔；cannot-create 有檔建不出（那幾個跳過、其他照傳）；missing 有檔機台上沒有（那幾個跳過、其他照傳）；failed 有檔沒傳成（機台中止或本機寫不進去，其他照傳）；list 列不出那個資料夾；no-desktop 機台的桌面沒有照預期反應，指令沒有執行；no-place 機台上找不到放指令的地方；odd-encoding 看不懂的畫面編碼；odd-message 看不懂的訊息；error 其他錯誤（系統給的原因）';

COMMENT ON COLUMN vncscp.vncscp.step IS '[send][fetch][link][term] 停在哪一步：version 版本、auth 驗證方式、challenge 密碼挑戰、result 登入結果、session 工作階段、mkdir 建資料夾、offer 問要不要收檔、send 上傳檔案內容、list 列資料夾、request 要一個檔、receive 下載檔案內容、delete 刪除、run-open 等「執行」視窗、run-paste 貼上那一行、run-start 等指令開始、run-done 等指令做完；沒成功才有，其他結束是空值';

COMMENT ON COLUMN vncscp.vncscp.detail IS '[send][fetch][link][term] 跟著那個結束的原文或對象，照實存：系統、.NET 或機台給的原因原文，驗證方式代碼、訊息代碼，或出事的那個資料夾、檔案；沒有是空值';

COMMENT ON COLUMN vncscp.vncscp.reply IS '[send][fetch][link][term][put][get] 收到的回覆原文，照實存：Windows 回報的錯誤訊息（含錯誤代碼）、UltraVNC 給的原因字或代碼、UltraVNC 建不出檔時回的那個檔名；沒有回覆（例：等太久、取消）是空值';

COMMENT ON COLUMN vncscp.vncscp.account_id IS '這一列屬於哪一個帳號（列級安全照它）；HelixStudio 是一台電腦一份，不分帳號，一律是空值：每一個連上的程式都看得到';

COMMENT ON COLUMN vncscp.vncscp.created_at IS '這一列建立的時刻，也就是那件事發生的時刻';

COMMENT ON COLUMN vncscp.vncscp.updated_at IS '這一列最後修改的時刻；只新增不改，所以跟 created_at 一樣';

-- 列級安全：空值的列誰都看得到；有帳號的列只有那個帳號看得到（程式每一次連上先 set_config('app.account_id', '', false)）
ALTER TABLE vncscp.vncscp ENABLE ROW LEVEL SECURITY;
CREATE POLICY see ON vncscp.vncscp USING (account_id IS NULL OR account_id = NULLIF(current_setting('app.account_id', true), '')::integer);

-- 程式帳號（helix_app）讀寫這張表；封存寫好一個月時 archive 的觸發器經 vncscp.vncscp_archive_remove 以它的身分移掉寫進檔的列
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE vncscp.vncscp TO helix_app;
GRANT USAGE, SELECT ON SEQUENCE vncscp.vncscp_id_seq TO helix_app;
