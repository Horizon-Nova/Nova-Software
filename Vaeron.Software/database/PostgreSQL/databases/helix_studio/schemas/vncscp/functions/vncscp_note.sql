-- VNCSCP：一台送完或測完沒成功的那一句（短句）：照怎麼結束、停在哪一步、跟著的原文寫；成功是空值
-- 最近送出與測試的「結果」、機台表的「狀態」與右邊選到的那一筆都寫同一句；收到的回覆、可能的原因、每個檔送到沒有另外寫在右邊（vw_vncscp）
-- 有檔建不出時那幾個跳過、其他照送：寫第一個建不出的檔名與一共幾個；取消時寫送到幾個檔、幾個送到一半
-- Rfb 每一步最多等 10 秒（連線本身的逾時），連不上等 Windows 回報
CREATE FUNCTION vncscp.vncscp_note(outcome text, step text, detail text, address text, spent_ms bigint, sent_bytes bigint, total_bytes bigint,
                                file_count integer, got_count integer, bad_count integer, half_count integer, bad_name text) RETURNS text
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE outcome
               WHEN 'ok' THEN NULL
               -- 取消：一個檔都還沒動到的寫等了幾秒；動到了寫送到幾個檔、幾個送到一半
               WHEN 'cancelled' THEN CASE WHEN coalesce(got_count, 0) + coalesce(half_count, 0) = 0 THEN '已取消（等了 ' || to_char(spent_ms / 1000.0, 'FM999990.0') || ' 秒）'
                                          ELSE '已取消 · 送到 ' || got_count || '/' || file_count || ' 個檔' || CASE WHEN half_count > 0 THEN '，' || half_count || ' 個送到一半' ELSE '' END END
               WHEN 'stopped' THEN CASE WHEN coalesce(got_count, 0) + coalesce(half_count, 0) = 0 THEN '已取消（等了 ' || to_char(spent_ms / 1000.0, 'FM999990.0') || ' 秒）'
                                        ELSE '已取消 · 送到 ' || got_count || '/' || file_count || ' 個檔' || CASE WHEN half_count > 0 THEN '，' || half_count || ' 個送到一半' ELSE '' END END
               WHEN 'unreachable' THEN '連不上 · ' || address || ' 沒有回應'
               WHEN 'refused' THEN '連不上 · ' || address || ' 沒有回應'
               WHEN 'rejected' THEN 'UltraVNC 拒絕連線 ' || address || '：' || coalesce(detail, '沒有附原因（多半是試錯太多次被暫時鎖住）')
               WHEN 'no-vnc-auth' THEN address || ' 不接受 VNC 密碼登入（它給的驗證方式：' || coalesce(detail, '') || '）'
               WHEN 'password' THEN 'UltraVNC 拒絕登入 ' || address || '：VNC 密碼不對'
               WHEN 'closed' THEN CASE step
                                      WHEN 'version' THEN address || ' 連上了，但沒有送出 VNC 的版本'
                                      WHEN 'auth' THEN address || ' 沒有回驗證方式'
                                      WHEN 'challenge' THEN address || ' 沒有送出密碼挑戰'
                                      WHEN 'result' THEN address || ' 沒有回登入結果'
                                      WHEN 'session' THEN '機台沒有回工作階段'
                                      WHEN 'mkdir' THEN '機台沒有回建資料夾 ' || coalesce(detail, '') || ' 的結果'
                                      WHEN 'offer' THEN '機台沒有回要不要收 ' || coalesce(detail, '')
                                      WHEN 'send' THEN '傳到一半斷線'
                                      ELSE address END || '：機台把連線關了'
               WHEN 'stalled' THEN CASE step
                                       WHEN 'version' THEN address || ' 連上了，但沒有送出 VNC 的版本'
                                       WHEN 'auth' THEN address || ' 沒有回驗證方式'
                                       WHEN 'challenge' THEN address || ' 沒有送出密碼挑戰'
                                       WHEN 'result' THEN address || ' 沒有回登入結果'
                                       WHEN 'session' THEN '機台沒有回工作階段'
                                       WHEN 'mkdir' THEN '機台沒有回建資料夾 ' || coalesce(detail, '') || ' 的結果'
                                       WHEN 'offer' THEN '機台沒有回要不要收 ' || coalesce(detail, '')
                                       ELSE address END || '：等了 10 秒'
               WHEN 'write-stalled' THEN '機台等了 10 秒還沒收下'
               WHEN 'aborted' THEN '機台中止了傳輸：' || coalesce(detail, '')
               WHEN 'refused-file' THEN '機台不收 ' || coalesce(detail, '')
               -- 建不出：第一個建不出的檔名，幾個就寫等幾個（舊的紀錄沒有每個檔的列，照 detail 的檔名寫）
               WHEN 'cannot-create' THEN '建不出 ' || coalesce(bad_name, regexp_replace(coalesce(detail, ''), '^.*\\', ''))
                                         || CASE WHEN bad_count > 1 THEN ' 等 ' || bad_count || ' 個檔' ELSE '' END
               WHEN 'odd-encoding' THEN '機台送來看不懂的畫面編碼 ' || coalesce(detail, '')
               WHEN 'odd-message' THEN '機台送來看不懂的訊息 ' || coalesce(detail, '')
               ELSE coalesce(detail, outcome) END
$$;

COMMENT ON FUNCTION vncscp.vncscp_note(text, text, text, text, bigint, bigint, bigint, integer, integer, integer, integer, text) IS 'VNCSCP：一台送完或測完沒成功的那一句短句（照 outcome、step、detail、IP:Port、花了幾毫秒、送了與要送的位元組、一共幾個檔、送到幾個、建不出幾個、送到一半幾個、第一個建不出的檔名）；成功是空值';
