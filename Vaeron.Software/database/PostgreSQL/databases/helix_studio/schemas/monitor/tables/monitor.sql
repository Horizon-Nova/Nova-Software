-- 軟體監控：只記在這台發生過的事，一件事一列，以 type 區分；現在專注誰、誰讓給它、誰沒有回應、上次專注怎麼調、表格怎麼排，由 vw_monitor 從這些列算
-- 每秒量到的 CPU、記憶體、網路，與黑盒子的紀錄（Windows 當下送出的、事件檢視器裡的）都不存在這裡
CREATE TABLE monitor.monitor (
    id             serial PRIMARY KEY,
    type           character varying(7) NOT NULL,
    exe_path       character varying(32767),
    focus_id       integer,
    adjust_id      integer,
    give_cpu       boolean,
    give_mem       boolean,
    give_net       boolean,
    focus_priority integer,
    give_priority  integer,
    cpu_cap        integer,
    net_limit      numeric(5,1),
    priority_from  integer,
    priority_to    integer,
    affinity_from  bigint,
    affinity_to    bigint,
    capped         boolean,
    blocked        boolean,
    throttled      boolean,
    table_name     character varying(7),
    layout         text,
    account_id     integer,
    created_at     timestamp with time zone NOT NULL DEFAULT now(),
    updated_at     timestamp with time zone NOT NULL DEFAULT now()
);

COMMENT ON TABLE monitor.monitor IS '軟體監控：在這台發生過的事，一件一列（focus、exclude、adjust、unfocus、restore、hang、recover、stop、layout）；每秒量到的值與黑盒子的紀錄不存';

COMMENT ON COLUMN monitor.monitor.id IS '流水號';

COMMENT ON COLUMN monitor.monitor.type IS 'focus＝開始專注一個軟體（連同詳細裡調的）；exclude＝那一次專注的一個排除項目；adjust＝因為專注改了一個軟體（專注的那一個調高，其他讓出）；unfocus＝那一次專注結束（按掉開關、重新專注它、專注的那一個停止）；restore＝把一筆 adjust 改回去；hang＝Windows 說它沒有回應；recover＝它恢復回應；stop＝沒有回應中的它停止了；layout＝使用者調了一張表的欄';

COMMENT ON COLUMN monitor.monitor.exe_path IS '[focus][exclude][adjust][hang][recover][stop] 軟體的完整路徑，照 Windows 給的大小寫，比對時不分大小寫';

COMMENT ON COLUMN monitor.monitor.focus_id IS '[exclude][adjust][unfocus] 屬於哪一次專注：focus 那一列的 id';

COMMENT ON COLUMN monitor.monitor.adjust_id IS '[restore] 改回去的是哪一筆：adjust 那一列的 id';

COMMENT ON COLUMN monitor.monitor.give_cpu IS '[focus] 其他軟體讓出 CPU、磁碟（優先順序調成 give_priority、CPU 使用率上限 cpu_cap）';

COMMENT ON COLUMN monitor.monitor.give_mem IS '[focus] 其他軟體沒在用的記憶體還給系統';

COMMENT ON COLUMN monitor.monitor.give_net IS '[focus] 其他軟體讓出網路（封鎖連線，或上傳頻寬上限 net_limit）';

COMMENT ON COLUMN monitor.monitor.focus_priority IS '[focus] 專注的那一支調成的 Windows 優先順序類別值（詳細裡選的；預設 128＝高）';

COMMENT ON COLUMN monitor.monitor.give_priority IS '[focus] 其他軟體調成的 Windows 優先順序類別值（詳細裡選的；預設 16384＝在標準以下）；有勾 CPU、磁碟才套';

COMMENT ON COLUMN monitor.monitor.cpu_cap IS '[focus] 其他軟體的 CPU 使用率上限 1～100 %；空的是不限制；有勾 CPU、磁碟才套';

COMMENT ON COLUMN monitor.monitor.net_limit IS '[focus] 其他軟體的上傳頻寬上限 MB/s（大於 0、最多 1250）；空的是封鎖連線；有勾網路才套';

COMMENT ON COLUMN monitor.monitor.priority_from IS '[adjust] 改之前的 Windows 優先順序類別值';

COMMENT ON COLUMN monitor.monitor.priority_to IS '[adjust] 改之後的 Windows 優先順序類別值；沒改優先順序（沒有讓出 CPU、或 Windows 不讓改）是空的';

COMMENT ON COLUMN monitor.monitor.affinity_from IS '[adjust] 專注的那一支改之前可以用哪幾顆核心（位元遮罩）；沒改是空的';

COMMENT ON COLUMN monitor.monitor.affinity_to IS '[adjust] 專注的那一支改之後可以用哪幾顆核心：全部核心少 1 顆（保留 1 顆給滑鼠、鍵盤和 HelixStudio）；沒改是空的';

COMMENT ON COLUMN monitor.monitor.capped IS '[adjust] 把它放進了 HelixStudio 的 CPU 使用率上限（Windows 工作物件）';

COMMENT ON COLUMN monitor.monitor.blocked IS '[adjust] 替它加了不准連網路的 Windows 防火牆規則';

COMMENT ON COLUMN monitor.monitor.throttled IS '[adjust] 替它加了上傳頻寬上限的 Windows QoS 原則';

COMMENT ON COLUMN monitor.monitor.table_name IS '[layout] 哪一張表：program＝軟體清單；net＝網路';

COMMENT ON COLUMN monitor.monitor.layout IS '[layout] 共用表格交回來的版面，一段 JSON：欄的順序、顯示或隱藏、凍結、寬、凍結標題列、照哪一欄排；格式是共用表格定的，沒有上限';

COMMENT ON COLUMN monitor.monitor.account_id IS '這一列屬於哪一個帳號（列級安全照它）；HelixStudio 是一台電腦一份，不分帳號，一律是空值：每一個連上的程式都看得到';

COMMENT ON COLUMN monitor.monitor.created_at IS '這一列建立的時刻，也就是這件事發生的時刻';

COMMENT ON COLUMN monitor.monitor.updated_at IS '這一列最後修改的時刻（只新增不改寫，等於建立的時刻）';

-- vw_monitor 照專注找它的排除項目、改動與結束，照路徑找同一個軟體的專注、改動與沒有回應，照改動找改回去的那一筆
CREATE INDEX monitor_focus ON monitor.monitor (focus_id, type) WHERE focus_id IS NOT NULL;
CREATE INDEX monitor_path ON monitor.monitor (lower(exe_path), type, id) WHERE exe_path IS NOT NULL;
CREATE INDEX monitor_adjust ON monitor.monitor (adjust_id) WHERE adjust_id IS NOT NULL;

-- 列級安全：空值的列誰都看得到；有帳號的列只有那個帳號看得到（程式每一次連上先 set_config('app.account_id', '', false)）
ALTER TABLE monitor.monitor ENABLE ROW LEVEL SECURITY;
CREATE POLICY see ON monitor.monitor USING (account_id IS NULL OR account_id = NULLIF(current_setting('app.account_id', true), '')::integer);

-- 程式帳號（helix_app）讀寫這張表
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE monitor.monitor TO helix_app;
GRANT USAGE, SELECT ON SEQUENCE monitor.monitor_id_seq TO helix_app;
