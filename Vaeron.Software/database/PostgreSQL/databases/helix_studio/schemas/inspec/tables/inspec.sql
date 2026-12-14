-- InSpecTool：每一列是一件發生過的事，是哪一種由 type 決定；只新增不改寫。現在的設定、欄位、量測程式、每一次執行走到哪裡，都由 vw_inspec 從這些事算出來；要記哪幾件（設定改了沒有、掃到哪幾支新的、欄位怎麼換先後）也由 vw_inspec 列好，程式照它整列寫進來
CREATE TABLE inspec.inspec (
    id          serial PRIMARY KEY,
    type        character varying(7) NOT NULL,
    ref_id      integer,
    setting_key character varying(12),
    enabled     boolean,
    number      numeric,
    path        character varying(32767),
    name        character varying(50),
    prompt      character varying(255),
    mode        character varying(7),
    editable    boolean,
    sort        integer,
    value       text,
    message     text,
    title       character varying(260),
    fields      jsonb,
    file_at     timestamp with time zone,
    exit_code   integer,
    export      text,
    account_id  integer,
    created_at  timestamp with time zone NOT NULL DEFAULT now(),
    updated_at  timestamp with time zone NOT NULL DEFAULT now()
);

-- vw_inspec 照種類與指向的那一列找事件
CREATE INDEX inspec_type_ref ON inspec.inspec (type, ref_id);

COMMENT ON TABLE inspec.inspec IS 'InSpecTool：每一列是一件發生過的事（setting 改一項設定、field 寫下一個欄位、drop 移除一個欄位、scan 掃一次搜尋資料夾、program 掃到一支新的或改過的量測程式、gone 掃的時候一支量測程式不見了、run 按下執行、absent 找不到 InSpec、prompt InSpec 問一個提示、alert InSpec 跳出別的對話框、finish InSpec 跑完、stop 操作員按了停止（關掉 InSpec、不歸檔）、abort InSpec 跑完之前就不見、lost 開跑後平台被關掉、write InSpec 寫出一筆結果、part 改了料號、path 打了路徑、pick 選了檔、skip 在歸檔視窗按了不歸檔、archive 寫進歸檔檔、miss 歸檔路徑都找不到）；只新增不改寫';

COMMENT ON COLUMN inspec.inspec.id IS '流水號';

COMMENT ON COLUMN inspec.inspec.type IS 'setting、field、drop、scan、program、gone、run、absent、prompt、alert、finish、stop、abort、lost、write、part、path、pick、skip、archive、miss（見表的說明）';

COMMENT ON COLUMN inspec.inspec.ref_id IS '[field] 改的是哪一個欄位（它第一次寫下的那一列；新的欄位是空的）；[drop] 移除哪一個欄位；[program][gone] 哪一次 scan；[absent][prompt][alert][finish][stop][abort][lost] 哪一次 run；[write] InSpecTool 跑完讀回來的那一次 run（InSpec 自己寫入是空的）；[part][path][pick][skip][archive][miss] 哪一筆 write';

COMMENT ON COLUMN inspec.inspec.setting_key IS '[setting] searchFolder 搜尋資料夾、logFolder 系統紀錄資料夾、backupFolder 備份輸出路徑、inputFile InSpec 寫入的檔、interval 條碼解析間隔、showResult 跑完顯示結果、leftWidth 量測頁左欄寬、recentLayout 最近執行那張表的版面';

COMMENT ON COLUMN inspec.inspec.enabled IS '[setting] 開關類的值（showResult）';

COMMENT ON COLUMN inspec.inspec.number IS '[setting] 數字類的值：interval 條碼停止輸入多久後開始解析（毫秒）、leftWidth px；[program] 量測程式的位元組數';

COMMENT ON COLUMN inspec.inspec.path IS '[setting] 路徑類的值（searchFolder、logFolder、backupFolder、inputFile），清掉是空的；[scan] 掃的資料夾；[program][gone] 量測程式完整路徑；[run] 執行的 .iwp 原檔；[path] 操作員打的歸檔路徑；[pick] 操作員選的檔；[archive] 實際寫進去的歸檔檔';

COMMENT ON COLUMN inspec.inspec.name IS '[field] 欄位名稱；設定頁的輸入框 MaxLength 也是 50';

COMMENT ON COLUMN inspec.inspec.prompt IS '[field] 對應的 InSpec 提示文字，完全相同（不分大小寫）才填；[prompt] InSpec 問的提示文字';

COMMENT ON COLUMN inspec.inspec.mode IS '[field] fill＝直接填；confirm＝先確認再填';

COMMENT ON COLUMN inspec.inspec.editable IS '[field] 量測頁上可否改';

COMMENT ON COLUMN inspec.inspec.sort IS '[field] 欄位的先後，也是條碼分段的順序';

COMMENT ON COLUMN inspec.inspec.value IS '[setting] 文字類的值（recentLayout 共用表格交出來的版面 JSON）；[prompt] 填進 InSpec 的值，空字串是沒填；[part] 操作員在歸檔視窗改成的料號';

COMMENT ON COLUMN inspec.inspec.message IS '[alert] InSpec 對話框上的字；[archive][miss] 歸檔檔落地時寫不進去的每一個檔系統回報的原文（磁碟或網路資料夾不在、沒有權限、被鎖住），以；接起來；都寫得進去是空的';

COMMENT ON COLUMN inspec.inspec.title IS '[write] 寫入當下 InSpec 標題列上開著的量測程式名稱；沒開著是空的';

COMMENT ON COLUMN inspec.inspec.fields IS '[run] 按下執行時每一個欄位的值；[write] 寫入當下量測頁每一個欄位的值；欄位名稱 → 值';

COMMENT ON COLUMN inspec.inspec.file_at IS '[program] 量測程式的修改時刻；[write] InSpec 寫入那個檔的時刻';

COMMENT ON COLUMN inspec.inspec.exit_code IS '[finish] iscmd 的回傳代碼';

COMMENT ON COLUMN inspec.inspec.export IS '[write] InSpec 寫出的這一筆內容（:BEGIN、:END 之間那一段）';

COMMENT ON COLUMN inspec.inspec.account_id IS '這一列屬於哪一個帳號（列級安全照它）；HelixStudio 是一台電腦一份，不分帳號，一律是空值：每一個連上的程式都看得到';

COMMENT ON COLUMN inspec.inspec.created_at IS '這件事發生的時刻';

COMMENT ON COLUMN inspec.inspec.updated_at IS '這一列寫進來的時刻（只新增不改寫，跟 created_at 一樣）';

-- 列級安全：空值的列誰都看得到；有帳號的列只有那個帳號看得到（程式每一次連上先 set_config('app.account_id', '', false)）
ALTER TABLE inspec.inspec ENABLE ROW LEVEL SECURITY;
CREATE POLICY see ON inspec.inspec USING (account_id IS NULL OR account_id = NULLIF(current_setting('app.account_id', true), '')::integer);

-- 程式帳號（helix_app）讀寫這張表；封存寫好一個月時 archive 的觸發器經 inspec.inspec_archive_remove 以它的身分移掉寫進檔的列
GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE inspec.inspec TO helix_app;
GRANT USAGE, SELECT ON SEQUENCE inspec.inspec_id_seq TO helix_app;
