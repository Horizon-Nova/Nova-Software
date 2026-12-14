-- 軟體監控：兩張表一開始的版面（共用表格的 JSON：欄的順序、哪幾欄藏起來、寬、照哪一欄排）；吃掉剩下的寬的那一欄不給寬
-- 軟體清單照畫布：路徑、CPU、記憶體、下載、上傳、閃退、狀態顯示，其他藏起來，照下載大到小排；網路照畫布四欄
-- 使用者調過就多一列 layout，vw_monitor 取最新的那一列
INSERT INTO monitor.monitor (type, table_name, layout) VALUES
    ('layout', 'program', '{"Order":["name","path","cpu","mem","down","up","disk","run","crash","signer","state","gpu","threads","handles"],"Shown":{"disk":false,"run":false,"signer":false,"gpu":false,"threads":false,"handles":false},"Frozen":[],"Head":true,"Widths":{"name":120,"cpu":56,"mem":72,"down":80,"up":80,"disk":80,"run":80,"crash":48,"signer":120,"state":160,"gpu":56,"threads":56,"handles":64},"Sort":"down","Desc":true}'),
    ('layout', 'net', '{"Order":["addr","dir","down","up"],"Shown":{},"Frozen":[],"Head":true,"Widths":{"dir":56,"down":80,"up":80},"Sort":"","Desc":false}');
