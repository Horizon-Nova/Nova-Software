-- 封存：紀錄不刪，過完的月份寫成檔放進封存資料夾；只存發生過的事，一件一列，只新增不改寫
-- 哪幾個主題要封存（source）寫在 seed；每個主題哪幾種列要封存、現在的樣子還要用哪幾列先留著，由那個主題自己的 {主題}_archive_rows() 決定；哪幾個月該封存、檔叫什麼、裡面放什麼、哪幾個月讀不到，都由 vw_archive 算
-- 現在的樣子還要用的列（例：還沒處理的一筆、每一台最後一次的結果）先留在資料庫；等那個主題不再留它，之後的封存才把它寫進那個月的下一個檔（YYYY-MM-2.json.gz）
-- 平台照 vw_archive 寫好一個月的檔，才寫一列 month（帶著寫進檔的每一列的流水號）；這一列寫進來的那一刻，觸發器請每個主題正好移掉那幾列
CREATE TABLE archive.archive (
    id          serial PRIMARY KEY,
    type        character varying(6) NOT NULL,
    table_name  character varying(63),
    month       date,
    file_name   character varying(255),
    records     integer,
    row_ids     jsonb,
    bytes       bigint,
    account     character varying(256),
    account_id  integer,
    created_at  timestamp with time zone NOT NULL DEFAULT now(),
    updated_at  timestamp with time zone NOT NULL DEFAULT now()
);

-- vw_archive 每一個月都照月份找它封存過的檔
CREATE INDEX archive_month ON archive.archive (month, type);

-- 一個月封存好了：寫進檔的那幾列從紀錄表移掉（檔已經寫好）
CREATE TRIGGER archive_remove AFTER INSERT ON archive.archive
    FOR EACH ROW WHEN (NEW.type = 'month')
    EXECUTE PROCEDURE archive.archive_remove();

COMMENT ON TABLE archive.archive IS '封存，只新增不改寫：source 一個要封存的主題；month 一個月的紀錄寫成了一個檔（寫進來時觸發器請每個主題移掉寫進檔的那幾列）';

COMMENT ON COLUMN archive.archive.id IS '流水號';

COMMENT ON COLUMN archive.archive.type IS 'source＝一個要封存的主題；month＝一個月封存好了';

COMMENT ON COLUMN archive.archive.table_name IS '[source] 哪一個主題：表、schema 與它的 {主題}_archive_rows()、{主題}_archive_remove() 都叫這個名字；PostgreSQL 名稱上限 63（函式名要再接 _archive_remove，主題名實際上要短於 48）';

COMMENT ON COLUMN archive.archive.month IS '[month] 封存的是哪一個月：那個月的第一天（台北）';

COMMENT ON COLUMN archive.archive.file_name IS '[month] 寫成的檔名（封存資料夾底下）：YYYY-MM.json.gz，同一個月再封存一次是 YYYY-MM-2.json.gz，照 vw_archive 取的';

COMMENT ON COLUMN archive.archive.records IS '[month] 檔裡有幾列紀錄（每一張紀錄表加起來）';

COMMENT ON COLUMN archive.archive.row_ids IS '[month] 寫進檔的每一列：{"主題": [流水號, …], …}，照 vw_archive 的 row_ids；寫進來時觸發器請每個主題正好移掉這幾列（移掉的都在檔裡，檔裡沒有的不移）';

COMMENT ON COLUMN archive.archive.bytes IS '[month] 寫好時檔有多大（位元組）';

COMMENT ON COLUMN archive.archive.account IS '[month] 封存時登入 Windows 的 網域\帳號（HelixStudio 開起來時自動封存）；source 是種子資料，空的';

COMMENT ON COLUMN archive.archive.account_id IS '這一列屬於哪一個帳號（列級安全照它）；HelixStudio 是一台電腦一份，不分帳號，一律是空值：每一個連上的程式都看得到';

COMMENT ON COLUMN archive.archive.created_at IS '這件事發生的時刻';

COMMENT ON COLUMN archive.archive.updated_at IS '這一列最後修改的時刻（只新增不改寫，等於建立的時刻）';

-- 列級安全：空值的列誰都看得到；有帳號的列只有那個帳號看得到（程式每一次連上先 set_config('app.account_id', '', false)）
ALTER TABLE archive.archive ENABLE ROW LEVEL SECURITY;
CREATE POLICY see ON archive.archive USING (account_id IS NULL OR account_id = NULLIF(current_setting('app.account_id', true), '')::integer);

-- 程式帳號（helix_app）讀寫這張表
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE archive.archive TO helix_app;
GRANT USAGE, SELECT ON SEQUENCE archive.archive_id_seq TO helix_app;
