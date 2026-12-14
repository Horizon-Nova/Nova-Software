-- 平台設定：只存發生過的事，一件一列，只新增不改寫；一種事一個 type
-- 每一項現在是什麼值、跟建議的一不一樣、哪一支工具的設定還開著幾秒，都由 vw_setting 從這些紀錄算
CREATE TABLE setting.setting (
    id           serial PRIMARY KEY,
    type         character varying(8) NOT NULL,
    setting_key  character varying(14),
    enabled      boolean,
    number       integer,
    path         character varying(32767),
    tool_no      character varying(255),
    minutes      integer,
    account      character varying(256),
    layout       text,
    start_id     integer,
    account_id   integer,
    created_at   timestamp with time zone NOT NULL DEFAULT now(),
    updated_at   timestamp with time zone NOT NULL DEFAULT now()
);

-- vw_setting 每一項都照代碼找它最新的那一次改動與建議值，每一支工具找它最新的那一次解鎖、鎖回
CREATE INDEX setting_key ON setting.setting (setting_key, type, created_at);
CREATE INDEX setting_tool ON setting.setting (tool_no, type, created_at);

-- vw_event_log 把一次使用者動作做出來的列併進那個動作
CREATE INDEX setting_start ON setting.setting (start_id) WHERE start_id IS NOT NULL;

COMMENT ON TABLE setting.setting IS '平台設定，只新增不改寫：fallback 資訊部建議的一個值（同一項最新的那一列算數；「回復建議值」照它改回去）；change 一次改值（同一項最新的那一列是現在的值，回復建議值也是一次改值）；unlock 一次用工具金鑰解開一支工具的設定；lock 一次提早鎖定一支工具的設定；layout 使用者調過一次表格的版面（同一張表最新的那一列算數）；revert 一次按「全部回復建議值」（之後沒有再改任何一項，那一顆就寫已回復）。每一項設定是開關、數字或路徑其中一種，只填那一欄';

COMMENT ON COLUMN setting.setting.id IS '流水號';

COMMENT ON COLUMN setting.setting.type IS 'fallback＝資訊部建議的一個值；change＝一次改值；unlock＝一次解開工具設定；lock＝一次提早鎖定工具設定；layout＝一次調過表格的版面；revert＝一次按全部回復建議值';

COMMENT ON COLUMN setting.setting.setting_key IS '[fallback][change] 哪一項：launchOnBoot 開機時自動啟動、source 套件庫資料夾、notifySound 通知音效、bigTargets 大按鈕模式、textScale 文字大小、screenAwake 使用中保持螢幕不休眠、highContrast 高對比顯示、toolKeyMinutes 工具設定解鎖多久、archiveDir 封存資料夾；最長的 toolKeyMinutes 是 14 個字；[layout] 哪一張表：log 日誌';

COMMENT ON COLUMN setting.setting.enabled IS '[fallback][change] 開關類（launchOnBoot、notifySound、bigTargets、screenAwake、highContrast）：開或關';

COMMENT ON COLUMN setting.setting.number IS '[fallback][change] 數字類：textScale 是百分比（100、115、130），toolKeyMinutes 是分鐘（5、15、30、60）';

COMMENT ON COLUMN setting.setting.path IS '[fallback][change] 路徑類（source、archiveDir）；建議值在這台電腦第一次開平台時照這台電腦的位置寫一列';

COMMENT ON COLUMN setting.setting.tool_no IS '[unlock][lock] 哪一支工具的設定';

COMMENT ON COLUMN setting.setting.minutes IS '[unlock] 這一次解開幾分鐘（當時 toolKeyMinutes 的值）';

COMMENT ON COLUMN setting.setting.layout IS '[layout] 共用表格交出來的版面 JSON（欄的順序、寬度、隱藏、凍結、凍結標題列、照哪一欄排），原樣存、原樣交回';

COMMENT ON COLUMN setting.setting.account IS '[change][unlock][lock][layout][revert] 誰做的：當時登入 Windows 的 網域\帳號；建議值是種子資料，空的';

COMMENT ON COLUMN setting.setting.start_id IS '[change][unlock][revert] 是哪一次使用者動作做的：那個動作開始時 event_log 那一筆 start 的流水號（解鎖工具設定、全部回復建議值、換封存資料夾：選資料夾或回復建議值時先搬封存檔，接著的改值算它做的）；日誌把這一列併進那個動作，不另列一筆。不是在這幾個動作裡改的、開始那一筆沒寫進去時是空值';

COMMENT ON COLUMN setting.setting.account_id IS '這一列屬於哪一個帳號（列級安全照它）；HelixStudio 是一台電腦一份，不分帳號，一律是空值：每一個連上的程式都看得到';

COMMENT ON COLUMN setting.setting.created_at IS '這件事發生的時刻';

COMMENT ON COLUMN setting.setting.updated_at IS '這一列最後修改的時刻（只新增不改寫，等於建立的時刻）';

-- 列級安全：空值的列誰都看得到；有帳號的列只有那個帳號看得到（程式每一次連上先 set_config('app.account_id', '', false)）
ALTER TABLE setting.setting ENABLE ROW LEVEL SECURITY;
CREATE POLICY see ON setting.setting USING (account_id IS NULL OR account_id = NULLIF(current_setting('app.account_id', true), '')::integer);

-- 程式帳號（helix_app）讀寫這張表
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE setting.setting TO helix_app;
GRANT USAGE, SELECT ON SEQUENCE setting.setting_id_seq TO helix_app;
