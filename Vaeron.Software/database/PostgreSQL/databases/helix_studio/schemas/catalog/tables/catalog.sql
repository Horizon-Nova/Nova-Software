-- 工具目錄：這台電腦對工具做過的每一件事，一件一列，只新增不改寫；一種事一個 type
-- 裝著哪幾支、開不開得了、自動啟動開著沒有、最近搜過什麼，都由 vw_catalog 從這些紀錄算
CREATE TABLE catalog.catalog (
    id           serial PRIMARY KEY,
    type         character varying(9) NOT NULL,
    tool_no      character varying(255),
    name         character varying(50),
    icon         character varying(50),
    cat          character varying(20),
    vendor       character varying(50),
    version      character varying(23),
    bytes        bigint,
    description  character varying(500),
    capabilities character varying(200)[],
    permissions  character varying(200)[],
    changelog    jsonb,
    guide        jsonb,
    entry        character varying(255),
    class        character varying(1023),
    settings     character varying(1023),
    home         character varying(32767),
    source       character varying(32767),
    autostart    boolean,
    code         text,
    expires_at   date,
    term         character varying(100),
    account      character varying(256),
    start_id     integer,
    account_id   integer,
    created_at   timestamp with time zone NOT NULL DEFAULT now(),
    updated_at   timestamp with time zone NOT NULL DEFAULT now(),
    -- 工具金鑰一定帶到期日：沒有日期的金鑰不算數，寫不進來
    CONSTRAINT catalog_key_expires CHECK (type <> 'key' OR (code IS NOT NULL AND expires_at IS NOT NULL))
);

-- vw_catalog 每一支工具都照代碼找它最新的那一次匯入、金鑰、自動啟動、開啟
CREATE INDEX catalog_tool ON catalog.catalog (tool_no, type, created_at);

-- vw_event_log 把一次使用者動作做出來的列併進那個動作
CREATE INDEX catalog_start ON catalog.catalog (start_id) WHERE start_id IS NOT NULL;

COMMENT ON TABLE catalog.catalog IS '工具目錄：這台電腦對工具做過的每一件事，一件一列，只新增不改寫。import 一次匯入（同一個代碼最新的那一次是裝著的版本）；remove 一次移除（最新一次匯入之後有移除就是沒裝著）；autostart 一次切自動啟動（最新的那一列是現在的狀態）；key 一把驗過的工具金鑰（最新的那一把是現在用的）；open 一次開啟工具；search 一次在指令面板選了工具時搜的字';

COMMENT ON COLUMN catalog.catalog.id IS '流水號；同一個代碼第一次匯入的那一列是側欄的先後';

COMMENT ON COLUMN catalog.catalog.type IS 'import＝一次匯入；remove＝一次移除；autostart＝一次切自動啟動；key＝一把驗過的工具金鑰；open＝一次開啟工具；search＝一次搜尋';

COMMENT ON COLUMN catalog.catalog.tool_no IS '[import][remove][autostart][key][open] 工具代碼，套件 manifest 的 tool_no；也是工具資料夾的名稱（tools\{tool_no}\{版本}），所以照 Windows 檔名上限 255';

COMMENT ON COLUMN catalog.catalog.name IS '[import] 工具名稱；manifest 的 name';

COMMENT ON COLUMN catalog.catalog.icon IS '[import] lucide 的圖示名稱；manifest 的 icon';

COMMENT ON COLUMN catalog.catalog.cat IS '[import] 分類；manifest 的 cat';

COMMENT ON COLUMN catalog.catalog.vendor IS '[import] 維護團隊；manifest 的 vendor';

COMMENT ON COLUMN catalog.catalog.version IS '[import] 匯入的版本；Windows 檔案版本 a.b.c.d 每段最大 65535，最長 23 個字';

COMMENT ON COLUMN catalog.catalog.bytes IS '[import] 套件檔的位元組數';

COMMENT ON COLUMN catalog.catalog.description IS '[import] 說明；manifest 的 description';

COMMENT ON COLUMN catalog.catalog.capabilities IS '[import] 這支工具會做的事，一條一個元素；manifest 的 capabilities，套件沒帶是空的';

COMMENT ON COLUMN catalog.catalog.permissions IS '[import] 會用到的權限，一條一個元素；manifest 的 permissions，套件沒帶是空的';

COMMENT ON COLUMN catalog.catalog.changelog IS '[import] 版本與更新說明，一則一個元素（ver、date、note），新到舊；套件沒帶是空的';

COMMENT ON COLUMN catalog.catalog.guide IS '[import] 操作說明，一步一個元素（text 這一步做什麼、image 截圖在套件裡的相對路徑，沒有圖就不寫），照步驟順序；套件沒帶是空的';

COMMENT ON COLUMN catalog.catalog.entry IS '[import] 開起來要載入的組件檔名';

COMMENT ON COLUMN catalog.catalog.class IS '[import] 組件裡那個畫面的型別全名；.NET 型別全名上限 1023';

COMMENT ON COLUMN catalog.catalog.settings IS '[import] 組件裡設定畫面的型別全名；空的就是這支工具沒有設定';

COMMENT ON COLUMN catalog.catalog.home IS '[import] 這一版的檔案解到哪一個資料夾；Windows 長路徑上限 32767';

COMMENT ON COLUMN catalog.catalog.source IS '[import] 匯入的那個套件檔在哪裡';

COMMENT ON COLUMN catalog.catalog.autostart IS '[autostart] 這一次切成自動啟動（true）或取消（false）';

COMMENT ON COLUMN catalog.catalog.code IS '[key] 操作員貼進來、驗過的那一串工具金鑰；每次開工具都重驗一次';

COMMENT ON COLUMN catalog.catalog.expires_at IS '[key] 這把金鑰用到哪一天（當天仍可用）；從金鑰上讀出來，一定有，完全免費發的是 9999-01-01';

COMMENT ON COLUMN catalog.catalog.term IS '[search] 搜尋的字；搜尋框的 MaxLength 也是 100';

COMMENT ON COLUMN catalog.catalog.account IS '[import][remove][autostart][key][open][search] 誰做的：當時登入 Windows 的 網域\帳號';

COMMENT ON COLUMN catalog.catalog.start_id IS '[import][remove][key] 是哪一次使用者動作做的：那個動作開始時 event_log 那一筆 start 的流水號（匯入工具套件、移除工具、啟用工具）；日誌把這一列併進那個動作，不另列一筆。開始那一筆沒寫進去時是空值';

COMMENT ON COLUMN catalog.catalog.account_id IS '這一列屬於哪一個帳號（列級安全照它）；HelixStudio 是一台電腦一份，不分帳號，一律是空值：每一個連上的程式都看得到';

COMMENT ON COLUMN catalog.catalog.created_at IS '這件事發生的時刻';

COMMENT ON COLUMN catalog.catalog.updated_at IS '這一列最後修改的時刻（只新增不改寫，等於建立的時刻）';

-- 列級安全：空值的列誰都看得到；有帳號的列只有那個帳號看得到（程式每一次連上先 set_config('app.account_id', '', false)）
ALTER TABLE catalog.catalog ENABLE ROW LEVEL SECURITY;
CREATE POLICY see ON catalog.catalog USING (account_id IS NULL OR account_id = NULLIF(current_setting('app.account_id', true), '')::integer);

-- 程式帳號（helix_app）讀寫這張表
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE catalog.catalog TO helix_app;
GRANT USAGE, SELECT ON SEQUENCE catalog.catalog_id_seq TO helix_app;
