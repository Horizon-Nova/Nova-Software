-- 設定的每一項第一次寫下：路徑還沒選；InSpec 寫入的檔 C:\InSpecTool\Input.txt（量測程式的自動匯出指到這裡）；條碼停止輸入 80 毫秒後解析；跑完顯示結果；量測頁左欄 380px
INSERT INTO inspec.inspec (type, setting_key, enabled, number, path) VALUES
    ('setting', 'searchFolder', NULL, NULL, NULL),
    ('setting', 'logFolder', NULL, NULL, NULL),
    ('setting', 'backupFolder', NULL, NULL, NULL),
    ('setting', 'inputFile', NULL, NULL, 'C:\InSpecTool\Input.txt'),
    ('setting', 'interval', NULL, 80, NULL),
    ('setting', 'showResult', true, NULL, NULL),
    ('setting', 'leftWidth', NULL, 380, NULL);

-- 預設欄位第一次寫下：順序就是條碼分段的順序，前三欄是料號、批號、壓合（組歸檔路徑）
INSERT INTO inspec.inspec (type, name, prompt, mode, editable, sort) VALUES
    ('field', '料號', 'Part Number', 'fill', true, 1),
    ('field', '批號', 'Lot Number', 'fill', true, 2),
    ('field', '壓合', 'Press', 'confirm', false, 3),
    ('field', '機台', 'Machine', 'fill', true, 4),
    ('field', '操作員', 'Operator', 'fill', true, 5);
