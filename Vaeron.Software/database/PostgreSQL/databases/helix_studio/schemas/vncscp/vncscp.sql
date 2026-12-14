-- VNCSCP：來源檔案、機台、每一次送出與測試
CREATE SCHEMA vncscp;

COMMENT ON SCHEMA vncscp IS 'VNCSCP：來源檔案、機台、每一次送出與測試';

-- 程式帳號看得到這個 schema 裡的東西；每一個表、view 自己再給權限
GRANT USAGE ON SCHEMA vncscp TO helix_app;
