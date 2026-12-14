-- 要封存的主題，一個一列 source：主題名（表、schema 與它的 {主題}_archive_rows()、{主題}_archive_remove() 都叫這個名字）
-- 哪幾種列是紀錄、現在的樣子還要用哪幾列先留著，寫在那個主題自己的 {主題}_archive_rows()；設定、欄位、版面這類整個要從它算的列不放

-- event_log 每一種列都是歷史（安裝、使用者的動作、錯誤），整張表封存
INSERT INTO archive.archive (type, table_name) VALUES ('source', 'event_log');

-- inspec 裡的紀錄（每一次執行與它的收尾、InSpec 寫出的每一筆與歸檔的事）；見 inspec.inspec_archive_rows()
INSERT INTO archive.archive (type, table_name) VALUES ('source', 'inspec');

-- VNCSCP 的上傳、下載、連線、指令與傳送的每一個檔；見 vncscp.vncscp_archive_rows()
INSERT INTO archive.archive (type, table_name) VALUES ('source', 'vncscp');
