-- VNCSCP：本機的資料夾、機台、每一次上傳、下載、連線與指令
CREATE SCHEMA vncscp;

COMMENT ON SCHEMA vncscp IS 'VNCSCP：本機的資料夾、機台、每一次上傳、下載、連線與指令';

-- 程式帳號看得到這個 schema 裡的東西；每一個表、view 自己再給權限
GRANT USAGE ON SCHEMA vncscp TO helix_app;
