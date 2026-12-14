-- 封存：紀錄表過完的月份寫成檔放進封存資料夾，寫好的列從紀錄表移掉
CREATE SCHEMA archive;

COMMENT ON SCHEMA archive IS '封存：紀錄表過完的月份寫成檔放進封存資料夾，寫好的列從紀錄表移掉';

-- 程式帳號看得到這個 schema 裡的東西；每一個表、view 自己再給權限
GRANT USAGE ON SCHEMA archive TO helix_app;
