-- InSpecTool：路徑裡有一層（資料夾名或檔名）超過 Windows 的 255 字上限：連著 256 個字都不是 \ 或 /
-- 寫成一個運算式，view 裡每一列算的時候可以直接展開，不必一列呼叫一次函式
CREATE FUNCTION inspec.inspec_overlong(path text) RETURNS boolean
LANGUAGE sql IMMUTABLE AS $$
    SELECT coalesce(path, '') ~ '[^\\/]{255}[^\\/]'
$$;

COMMENT ON FUNCTION inspec.inspec_overlong(text) IS 'InSpecTool：路徑裡有一層超過 Windows 的 255 字上限';
