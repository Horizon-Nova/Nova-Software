-- InSpecTool：檔名不能用的字（< > : " / \ | ? * 與控制字元）換成 _，前後空白去掉；歸檔路徑的每一段都先過它
CREATE FUNCTION inspec.inspec_safe(value text) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT regexp_replace(btrim(coalesce(value, '')), '[<>:"/\\|?*[:cntrl:]]', '_', 'g')
$$;

COMMENT ON FUNCTION inspec.inspec_safe(text) IS 'InSpecTool：檔名不能用的字換成 _，前後空白去掉';
