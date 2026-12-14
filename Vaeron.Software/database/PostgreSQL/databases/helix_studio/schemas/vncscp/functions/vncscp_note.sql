-- VNCSCP：一台上傳、下載、連線或一行指令沒成功的那一句（短句）：照是哪一種、怎麼結束、停在哪一步、跟著的原文寫；成功是空值
-- 紀錄的「結果」、機台表的「狀態」與右邊選到的那一筆都寫同一句；收到的回覆、可能的原因、每個檔傳成功沒有另外寫在右邊（vw_vncscp）
-- 有檔沒傳成時那幾個跳過、其他照傳：寫第一個沒傳成的檔名與一共幾個；取消時寫傳到幾個檔、幾個傳到一半
-- Rfb 每一步最多等 10 秒（連線本身的逾時），連不上等 Windows 回報
CREATE FUNCTION vncscp.vncscp_note(run_type text, outcome text, step text, detail text, address text, spent_ms bigint,
                                file_count integer, got_count integer, bad_count integer, half_count integer, bad_name text) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE outcome
               WHEN 'ok' THEN NULL
               -- 取消：指令是中斷；一個檔都還沒動到的寫等了幾秒；動到了寫傳到幾個檔、幾個傳到一半
               WHEN 'cancelled' THEN CASE WHEN run_type = 'term' THEN '已中斷（等了 ' || to_char(spent_ms / 1000.0, 'FM999990.0') || ' 秒），機台上那一行可能還在跑'
                                          WHEN coalesce(got_count, 0) + coalesce(half_count, 0) = 0 THEN '已取消（等了 ' || to_char(spent_ms / 1000.0, 'FM999990.0') || ' 秒）'
                                          ELSE '已取消 · 傳到 ' || got_count || '/' || file_count || ' 個檔' || CASE WHEN half_count > 0 THEN '，' || half_count || ' 個傳到一半' ELSE '' END END
               WHEN 'stopped' THEN CASE WHEN coalesce(got_count, 0) + coalesce(half_count, 0) = 0 THEN '已取消（等了 ' || to_char(spent_ms / 1000.0, 'FM999990.0') || ' 秒）'
                                        ELSE '已取消 · 傳到 ' || got_count || '/' || file_count || ' 個檔' || CASE WHEN half_count > 0 THEN '，' || half_count || ' 個傳到一半' ELSE '' END END
               WHEN 'unreachable' THEN '連不上 · ' || address || ' 沒有回應'
               WHEN 'refused' THEN '連不上 · ' || address || ' 沒有回應'
               WHEN 'rejected' THEN '連不上 · UltraVNC 拒絕連線 ' || address || '：' || coalesce(detail, '沒有附原因（多半是試錯太多次被暫時鎖住）')
               WHEN 'no-vnc-auth' THEN '連不上 · ' || address || ' 不接受 VNC 密碼登入（它給的驗證方式：' || coalesce(detail, '') || '）'
               WHEN 'password' THEN '連不上 · UltraVNC 拒絕登入 ' || address || '：VNC 密碼不對'
               WHEN 'closed' THEN CASE step
                                      WHEN 'version' THEN '連不上 · ' || address || ' 連上了，但沒有送出 VNC 的版本'
                                      WHEN 'auth' THEN '連不上 · ' || address || ' 沒有回驗證方式'
                                      WHEN 'challenge' THEN '連不上 · ' || address || ' 沒有送出密碼挑戰'
                                      WHEN 'result' THEN '連不上 · ' || address || ' 沒有回登入結果'
                                      WHEN 'session' THEN '機台沒有回工作階段'
                                      WHEN 'mkdir' THEN '機台沒有回建資料夾 ' || coalesce(detail, '') || ' 的結果'
                                      WHEN 'offer' THEN '機台沒有回要不要收 ' || coalesce(detail, '')
                                      WHEN 'send' THEN '傳到一半斷線'
                                      WHEN 'list' THEN '機台沒有回 ' || coalesce(nullif(detail, ''), '磁碟清單') || ' 裡有什麼'
                                      WHEN 'request' THEN '機台沒有回 ' || coalesce(detail, '') || ' 的檔頭'
                                      WHEN 'receive' THEN '傳到一半斷線'
                                      WHEN 'delete' THEN '機台沒有回刪除 ' || coalesce(detail, '') || ' 的結果'
                                      WHEN 'run-open' THEN '等機台開「執行」視窗時斷線'
                                      WHEN 'run-paste' THEN '等機台貼上指令時斷線'
                                      WHEN 'run-start' THEN '等指令開始時斷線'
                                      WHEN 'run-done' THEN '指令還沒做完就斷線'
                                      ELSE address END || '：機台把連線關了'
               WHEN 'stalled' THEN CASE step
                                       WHEN 'version' THEN '連不上 · ' || address || ' 連上了，但沒有送出 VNC 的版本'
                                       WHEN 'auth' THEN '連不上 · ' || address || ' 沒有回驗證方式'
                                       WHEN 'challenge' THEN '連不上 · ' || address || ' 沒有送出密碼挑戰'
                                       WHEN 'result' THEN '連不上 · ' || address || ' 沒有回登入結果'
                                       WHEN 'session' THEN '機台沒有回工作階段'
                                       WHEN 'mkdir' THEN '機台沒有回建資料夾 ' || coalesce(detail, '') || ' 的結果'
                                       WHEN 'offer' THEN '機台沒有回要不要收 ' || coalesce(detail, '')
                                       WHEN 'list' THEN '機台沒有回 ' || coalesce(nullif(detail, ''), '磁碟清單') || ' 裡有什麼'
                                       WHEN 'request' THEN '機台沒有回 ' || coalesce(detail, '') || ' 的檔頭'
                                       WHEN 'receive' THEN '機台沒有接著送 ' || coalesce(detail, '')
                                       WHEN 'delete' THEN '機台沒有回刪除 ' || coalesce(detail, '') || ' 的結果'
                                       ELSE address END || '：等了 10 秒'
               WHEN 'write-stalled' THEN '機台等了 10 秒還沒收下'
               WHEN 'aborted' THEN '機台中止了傳輸：' || coalesce(detail, '')
               -- 鎖定中、沒有人登入、設定關掉了，UltraVNC 回的都是同一個「不開放」，分不出是哪一種
               WHEN 'refused-file' THEN CASE WHEN step = 'session' THEN 'UltraVNC 不開放檔案傳輸（機台鎖定中、沒有登入桌面，或設定關掉了）' || CASE WHEN run_type = 'term' THEN '，指令沒有執行' ELSE '' END
                                             ELSE '機台不收 ' || coalesce(detail, '') END
               -- 有檔沒傳成：第一個的檔名，幾個就寫等幾個
               WHEN 'cannot-create' THEN '建不出 ' || coalesce(bad_name, regexp_replace(coalesce(detail, ''), '^.*\\', ''))
                                         || CASE WHEN bad_count > 1 THEN ' 等 ' || bad_count || ' 個檔' ELSE '' END
               WHEN 'missing' THEN '機台上沒有 ' || coalesce(bad_name, regexp_replace(coalesce(detail, ''), '^.*\\', ''))
                                   || CASE WHEN bad_count > 1 THEN ' 等 ' || bad_count || ' 個檔' ELSE '' END
               WHEN 'failed' THEN coalesce(bad_name, regexp_replace(coalesce(detail, ''), '^.*\\', '')) || CASE WHEN bad_count > 1 THEN ' 等 ' || bad_count || ' 個檔' ELSE '' END || '沒傳成'
               WHEN 'list' THEN '列不出 ' || coalesce(nullif(detail, ''), '磁碟清單')
               WHEN 'mkdir' THEN '建不出 ' || coalesce(detail, '')
               WHEN 'delete' THEN '刪不掉 ' || coalesce(detail, '')
               WHEN 'no-desktop' THEN '機台的桌面沒有反應，指令沒有執行'
               WHEN 'no-place' THEN '機台上找不到放指令的地方（固定磁碟上沒有 ProgramData），指令沒有執行'
               WHEN 'odd-encoding' THEN '機台送來看不懂的畫面編碼 ' || coalesce(detail, '')
               WHEN 'odd-message' THEN '機台送來看不懂的訊息 ' || coalesce(detail, '')
               ELSE coalesce(detail, outcome) END
$$;

COMMENT ON FUNCTION vncscp.vncscp_note(text, text, text, text, text, bigint, integer, integer, integer, integer, text) IS 'VNCSCP：一台上傳、下載、連線或一行指令沒成功的那一句短句（照哪一種 send／fetch／link／term、outcome、step、detail、IP:Port、花了幾毫秒、一共幾個檔、傳到幾個、沒傳成幾個、傳到一半幾個、第一個沒傳成的檔名）；成功是空值';
