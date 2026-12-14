-- 不屬於任何一個主題的事：安裝檔做完或做不成的一步、使用者的一個動作開始與做完、沒被接住的錯誤、畫面沒有回應；一件一列，只新增不改寫
-- 對著工具做的事記在 catalog，改設定、解鎖記在 setting；日誌頁由 vw_event_log 把三張表接在一起
-- 過完的月份由平台封存成檔（見 archive），寫好才從這裡移掉；日誌頁照日期範圍把封存的接回來
CREATE TABLE event_log.event_log (
    id            serial PRIMARY KEY,
    type          character varying(10) NOT NULL,
    account       character varying(256),
    tool_no       character varying(255),
    action        character varying(50),
    function_name character varying(2047),
    input         jsonb,
    start_id      integer,
    message       text,
    stack_trace   text,
    account_id    integer,
    created_at    timestamp with time zone NOT NULL DEFAULT now(),
    updated_at    timestamp with time zone NOT NULL DEFAULT now()
);

-- vw_event_log 做完的那一筆找它開始的那一筆算花多久；vw_archive 照月份找要封存的列
CREATE INDEX event_log_start ON event_log.event_log (start_id);
CREATE INDEX event_log_created ON event_log.event_log (created_at);

COMMENT ON TABLE event_log.event_log IS '不屬於任何一個主題的事：安裝檔做完的每一步、安裝檔做不成的那一步、使用者的一個動作開始與做完（成功或失敗）、每一個沒被接住的錯誤、每一次畫面沒有回應（畫面執行緒一直忙超過 5 秒），一件一列，只新增不改寫；過完的月份封存成檔後從這裡移掉';

COMMENT ON COLUMN event_log.event_log.id IS '流水號';

COMMENT ON COLUMN event_log.event_log.type IS 'setup＝安裝檔做完的一步（安裝、更新、移除）；setup_fail＝安裝檔做不成的那一步；start＝使用者的一個動作開始；success＝那個動作做完、成功；failure＝那個動作做完、沒做成；error＝沒被接住的錯誤，或動作做到一半出的錯；hang＝畫面沒有回應（畫面執行緒一直忙超過 5 秒，平台的看門狗記的）';

COMMENT ON COLUMN event_log.event_log.account IS '誰：當時登入 Windows 的帳號（平台寫 網域\帳號，安裝檔寫帳號）';

COMMENT ON COLUMN event_log.event_log.tool_no IS '[start][success][failure][error] 哪一支工具做的，或平台對著哪一支工具做的（啟用工具、移除工具、解鎖工具設定）：catalog 的 tool_no；平台不對著某一支工具的動作、匯入（開始時還不知道是哪一支，由 catalog 的 start_id 認）、不知道是哪一支的錯誤是空的';

COMMENT ON COLUMN event_log.event_log.action IS '[start][success][failure][error] 哪一個使用者動作：做的那一端給的名稱（例：執行量測），最長 50 個字；不在動作裡的錯誤是空的';

COMMENT ON COLUMN event_log.event_log.function_name IS '由哪一支方法處理：[setup][setup_fail] Setup.安裝檔的那一段；[start][success][failure] 做這個動作的方法（型別.方法）；[error] 動作裡的錯誤是做這個動作的方法，其他是例外的 TargetSite（型別.方法）；[hang] 卡住時畫面執行緒正在做的那一件（型別.方法），讀不到是空的。.NET 型別全名 1023 ＋ 方法名 1023';

COMMENT ON COLUMN event_log.event_log.input IS '[start][success][failure][error] 這一次用了什麼值：一項一個元素（name 名稱、value 值），照給的順序；動作的每一筆都帶著同一份，出錯那一筆看得出是在做什麼的時候壞的';

COMMENT ON COLUMN event_log.event_log.start_id IS '[success][failure][error] 這一次是哪一次開始：start 那一列的流水號，算花多久用；不在動作裡的錯誤、開始那一筆沒寫進去時是空的';

COMMENT ON COLUMN event_log.event_log.message IS '原文：[setup][setup_fail] 安裝檔那一步的結果；[failure] 沒做成的原因（做到一半出錯時是空的，原文在那一筆 error）；[error] 例外的 Message，不另外組句子；[hang] 卡了幾秒與那一刻 HelixStudio 自己的 CPU、私人記憶體、控制代碼、執行緒、GDI 與 USER 物件，畫面執行緒這段時間做了幾件；[start][success] 空的';

COMMENT ON COLUMN event_log.event_log.stack_trace IS '[error] 整條例外鏈：最外層與包在裡面的每一層例外的訊息與呼叫堆疊';

COMMENT ON COLUMN event_log.event_log.account_id IS '這一列屬於哪一個帳號（列級安全照它）；HelixStudio 是一台電腦一份，不分帳號，一律是空值：每一個連上的程式都看得到';

COMMENT ON COLUMN event_log.event_log.created_at IS '發生的時刻';

COMMENT ON COLUMN event_log.event_log.updated_at IS '這一列最後修改的時刻（只新增不改寫，等於建立的時刻）';

-- 列級安全：空值的列誰都看得到；有帳號的列只有那個帳號看得到（程式每一次連上先 set_config('app.account_id', '', false)）
ALTER TABLE event_log.event_log ENABLE ROW LEVEL SECURITY;
CREATE POLICY see ON event_log.event_log USING (account_id IS NULL OR account_id = NULLIF(current_setting('app.account_id', true), '')::integer);

-- 程式帳號（helix_app）讀寫這張表；封存寫好一個月時 archive 的觸發器經 event_log.event_log_archive_remove 以它的身分移掉寫進檔的列
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE event_log.event_log TO helix_app;
GRANT USAGE, SELECT ON SEQUENCE event_log.event_log_id_seq TO helix_app;
