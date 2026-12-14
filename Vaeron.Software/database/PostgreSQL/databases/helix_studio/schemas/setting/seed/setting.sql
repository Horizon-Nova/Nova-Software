-- 每一項資訊部建議的值；套件庫資料夾的建議值跟著每一台電腦的帳號走，平台第一次開起來時才寫
INSERT INTO setting.setting (type, setting_key, enabled, number)
VALUES
    ('fallback', 'launchOnBoot', true, NULL),
    ('fallback', 'notifySound', false, NULL),
    ('fallback', 'bigTargets', false, NULL),
    ('fallback', 'textScale', NULL, 100),
    ('fallback', 'screenAwake', true, NULL),
    ('fallback', 'highContrast', false, NULL),
    ('fallback', 'toolKeyMinutes', NULL, 5);
