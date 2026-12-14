-- VNCSCP：機台上的資料夾照名稱排用的排序規則：名稱裡的數字照大小比（2 排在 10 前面），其他照 ICU 的英文排法
CREATE COLLATION vncscp.vncscp_name (provider = icu, locale = 'en@colNumeric=yes');

COMMENT ON COLLATION vncscp.vncscp_name IS 'VNCSCP：機台上的資料夾照名稱排（vw_vncscp 的 entry 列）：名稱裡連著的數字照數值比（2 排在 10 前面），其他照 ICU 的英文排法';
