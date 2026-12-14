; HelixStudio 的安裝程式：值都從旁邊的 installer.json 來，由 deploy\Desktop 的打包程式帶參數編譯
;   AppId          產品的 AppId；定了就不換，換了 Windows 會把新版當成另一套軟體
;   AppName        「新增或移除程式」與開始功能表上的名字
;   InstallFolder  裝在 Program Files 底下的資料夾名
;   DataFolder     ProgramData 底下的資料夾名，也是開機自動啟動在登錄檔裡那一項的名字
;   Service        資料庫服務的名字
;   Port           資料庫只聽本機的這個埠
;   Icon           安裝程式的圖示
;   Legal          使用者授權合約所在的資料夾
;   Messages       安裝程式畫面上的繁體中文字（每個產品共用，在 deploy\Desktop）
;   Arch           x64 或 x86
;   MinOs          最低 Windows 版本：10.0 或 6.1sp1
;   Dist           這一版平台發佈出來的資料夾（.NET 執行環境已經包在裡面，不靠這台電腦裝的 .NET）
;   Pg             這一版帶的 PostgreSQL：...\{PostgreSQL 版本}\pgsql（bin、lib、share）
;   Redists        這一版要一併安裝的 VC++ 執行元件所在的資料夾，裡面每一個都會裝
;   NeedKb         Windows 7 要先有的系統更新（Win7 上的 .NET 6 要 KB3063858）；沒有就是空的
;   DatabaseVersion 資料庫結構是哪一版定的；這台電腦記下的跟它不一樣，就刪掉舊的資料庫照 init.sql 重建
;   Database       資料庫結構的資料夾（init.sql 是唯一的入口：討論好的結構，安裝時照它建表）
; 操作說明是旁邊的 user-guide.txt：裝進安裝資料夾，開始功能表放一個捷徑
; 安裝前先顯示使用者授權合約，按「我同意」才能繼續

#define Exe AddBackslash(Dist) + "HelixStudio.exe"
#define Manual "user-guide.txt"
; 資料庫的資料只有同一個 PostgreSQL 版本讀得懂：資料放在以它命名的資料夾，換版本就是一個新的空資料庫，舊的留著不動
#define PgBuild ExtractFileName(ExtractFileDir(Pg))

[Setup]
AppId={{{#AppId}}
AppName={#AppName}
AppVersion={#GetStringFileInfo(Exe, "ProductVersion")}
AppPublisher=曜域科技 Vaeron
AppCopyright=Copyright © 2026 曜域科技 Vaeron
DefaultDirName={autopf}\{#InstallFolder}
DefaultGroupName={#AppName}
UninstallDisplayIcon={app}\HelixStudio.exe
SetupIconFile={#Icon}
LicenseFile={#Legal}\EULA.txt
MinVersion={#MinOs}
PrivilegesRequired=admin
; 每次安裝都寫一份安裝紀錄（{log}）：失敗時訊息指給操作員看，每一支程式印出的訊息都在裡面
SetupLogging=yes
#if Arch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Languages]
Name: "cht"; MessagesFile: "{#Messages}"

[Dirs]
; 安裝檔寫給平台的連線設定放這裡；平台第一次開起來把它鎖進操作員自己的保險箱並刪掉明文，所以操作員要能改這個資料夾
Name: "{commonappdata}\{#DataFolder}"; Permissions: users-modify

[Files]
Source: "{#Dist}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "{#Pg}\*"; DestDir: "{app}\pgsql"; Flags: ignoreversion recursesubdirs
Source: "{#SourcePath}{#Manual}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Database}\*"; DestDir: "{app}\database"; Flags: ignoreversion recursesubdirs
Source: "{#Redists}\*.exe"; DestDir: "{tmp}\redist"; Flags: deleteafterinstall

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\HelixStudio.exe"
Name: "{group}\{#AppName} 操作說明"; Filename: "{app}\{#Manual}"

; 開機時自動啟動是平台照設定寫的；移除時一併拿掉，不留一個指向已刪掉程式的啟動項目
[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "{#DataFolder}"; ValueType: none; Flags: uninsdeletevalue dontcreatekey

; 舊的版本裝的操作說明檔叫「操作說明.txt」：更新時拿掉，安裝資料夾只留現在這一份
[InstallDelete]
Type: files; Name: "{app}\操作說明.txt"

; 資料庫服務剛停時 PostgreSQL 的檔案可能還被鎖著一下，移除時整個資料夾再清一次，不留空殼
[UninstallDelete]
Type: filesandordirs; Name: "{app}\pgsql"

[Code]
const
  AppId = '{#AppId}';
  DataFolder = '{#DataFolder}';
  Service = '{#Service}';
  Port = '{#Port}';
  NeedKb = '{#NeedKb}';
  PgBuild = '{#PgBuild}';
  DatabaseVersion = '{#DatabaseVersion}';
  { 平台「開機就以系統管理員啟動」登記在工作排程器的工作名；和 HelixStudio Core\Elevation.TaskName、ProcessMonitor 要一致 }
  ElevationTask = 'HelixStudio 以系統管理員啟動';

{ 這個 PostgreSQL 版本的資料、密碼、資料庫結構版本：只給系統管理員與 SYSTEM；移除平台時留著，重裝接著用 }
function DbDir: String;
begin
  Result := ExpandConstant('{commonappdata}\') + DataFolder + '\db\' + PgBuild;
end;

function DataDir: String;
begin
  Result := DbDir + '\pgdata';
end;

function KeyFile: String;
begin
  Result := DbDir + '\db.key';
end;

{ 資料庫物件的擁有者 helix_owner 的密碼：這台電腦第一次裝這一版時產生，跟 db.key 放在只有系統管理員與 SYSTEM 讀得到的資料夾 }
function OwnerFile: String;
begin
  Result := DbDir + '\owner.key';
end;

{ 程式連資料庫的帳號 helix_app 的密碼：同上；平台的連線設定寫的是這一個，不是 superuser 也不是擁有者 }
function AppFile: String;
begin
  Result := DbDir + '\app.key';
end;

{ 這台電腦的資料表是照哪一版的結構建的 }
function SchemaFile: String;
begin
  Result := DbDir + '\database.txt';
end;

function Bin(Name: String): String;
begin
  Result := ExpandConstant('{app}\pgsql\bin\') + Name;
end;

{ 執行一支程式並等它結束；回傳結束碼，沒跑起來回傳 -1。程式印出的訊息寫進安裝紀錄；參數可能帶密碼，紀錄只寫程式名稱 }
function Run(FileName, Params: String): Integer;
var
  Code: Integer;
begin
  if ExecAndLogOutput(FileName, Params, '', SW_HIDE, ewWaitUntilTerminated, Code, nil) then
    Result := Code
  else
    Result := -1;
  Log(ExtractFileName(FileName) + ' 結束碼 ' + IntToStr(Result));
end;

{ 這台電腦有沒有裝某一個 Windows 更新 }
function HasUpdate(Kb: String): Boolean;
var
  Names: TArrayOfString;
  I, Root: Integer;
begin
  Result := False;
  if IsWin64 then Root := HKLM64 else Root := HKLM;
  if RegGetSubkeyNames(Root, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages', Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if Pos(Uppercase(Kb), Uppercase(Names[I])) > 0 then
        Result := True;
end;

{ 這一版要的 Windows 更新只有 Windows 7（6.1）需要；這台是 Windows 7 又沒裝，平台裝了也跑不起來，說清楚要先裝哪一個 }
function InitializeSetup: Boolean;
begin
  Result := (NeedKb = '') or ((GetWindowsVersion shr 16) <> $0601) or HasUpdate(NeedKb);
  if not Result then
    SuppressibleMsgBox('這台電腦缺少 Windows 更新 ' + NeedKb + '。' + #13#10#13#10 +
      '{#AppName} 在 Windows 7 上要有這個更新才能執行。請先從 Windows Update 或微軟下載中心安裝 ' + NeedKb + '，再執行一次這個安裝檔。',
      mbCriticalError, MB_OK, IDOK);
end;

{ 這台電腦以另一個位元裝著的同一套軟體（x64 改裝 x32 或反過來）的移除程式；沒有就是空字串 }
function OtherUninstaller: String;
var
  Root: Integer;
  Value: String;
begin
  Result := '';
  if Is64BitInstallMode then Root := HKLM32 else Root := HKLM64;
  if IsWin64 and RegQueryStringValue(Root, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{' + AppId + '}_is1', 'UninstallString', Value) then
    Result := RemoveQuotes(Value);
end;

{ 換檔之前：先停資料庫服務，PostgreSQL 的檔案才換得掉；另一個位元裝著的那一份先靜默移除，不留兩份（它的資料庫資料照樣留著） }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  Run(ExpandConstant('{sys}\net.exe'), 'stop ' + Service);
  if OtherUninstaller <> '' then
    Run(OtherUninstaller, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART');
end;

{ 一組隨機的英數字密碼 }
function NewPassword: String;
var
  Chars: String;
  I: Integer;
begin
  Chars := 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789';
  Result := '';
  for I := 1 to 32 do
    Result := Result + Chars[Random(Length(Chars)) + 1];
end;

{ 用 psql 對資料庫執行一段 SQL 或一個檔；回傳結束碼。
  Windows 版 psql 不讀連線字串後面的參數：參數放前面，連線字串用 -d 帶；-w 不問密碼，連不上直接回錯。
  SQL 檔是 UTF-8，psql 在主控台會照主控台的編碼（繁中是 Big5）送字，先講明是 UTF-8 }
function Psql(Password, Database, What: String): Integer;
begin
  Result := Run(Bin('psql.exe'), '-v ON_ERROR_STOP=1 -q -w -c "set client_encoding to ''UTF8''" ' + What + ' -d "host=localhost port=' + Port + ' user=helix password=' + Password + ' dbname=' + Database + '"');
end;

{ 一個資料夾裡的每一個檔，照檔名順序 }
function FilesIn(Folder, Pattern: String): TArrayOfString;
var
  Found: TFindRec;
  Names: TStringList;
  I: Integer;
begin
  Names := TStringList.Create;
  Names.Sorted := True;
  if FindFirst(AddBackslash(Folder) + Pattern, Found) then
  begin
    repeat
      Names.Add(Found.Name);
    until not FindNext(Found);
    FindClose(Found);
  end;
  SetArrayLength(Result, Names.Count);
  for I := 0 to Names.Count - 1 do
    Result[I] := Names[I];
  Names.Free;
end;

function ReadText(FileName: String): String;
var
  Raw: AnsiString;
begin
  Raw := '';
  LoadStringFromFile(FileName, Raw);
  Result := Trim(String(Raw));
end;

{ 這一次做了哪幾步：每一步一列，資料庫起來之後一次寫進 event_log（type setup＝安裝檔做完的一步、setup_fail＝安裝檔做不成的那一步） }
var
  Steps: TArrayOfString;
  Secret: String;
  OwnerSecret: String;
  AppSecret: String;

{ 記下一步：什麼種類、哪一段、結果；CSV 一列，欄位照 event_log 的 type、account、function_name、message、created_at }
procedure Note(Kind, Where, What: String);
begin
  SetArrayLength(Steps, GetArrayLength(Steps) + 1);
  Steps[GetArrayLength(Steps) - 1] := '"' + Kind + '","' + GetUserNameString + '","Setup.' + Where + '","' + What + '","' + GetDateTimeString('yyyy-mm-dd hh:nn:ss', '-', ':') + '"';
end;

{ 把記下的每一步寫進 event_log；資料庫還沒起來就寫不進去，那幾步只在安裝紀錄裡 }
procedure Flush;
var
  Csv: String;
begin
  if (GetArrayLength(Steps) = 0) or (Secret = '') then Exit;
  Csv := AddBackslash(GetTempDir) + 'helix-setup-steps.csv';
  SaveStringsToUTF8FileWithoutBOM(Csv, Steps, False);
  StringChangeEx(Csv, '\', '/', True);
  if Psql(Secret, 'helix_studio', '-c "\copy event_log.event_log (type, account, function_name, message, created_at) from ''' + Csv + ''' with (format csv)"') = 0 then
    SetArrayLength(Steps, 0);
  DeleteFile(AddBackslash(GetTempDir) + 'helix-setup-steps.csv');
end;

{ 這一次安裝停在哪一步；空的是每一步都做完了 }
var
  Failure: String;

{ 停在這一步：記進日誌，結束頁寫出停在哪一步、安裝紀錄在哪、怎麼重試 }
procedure Fail(What: String);
begin
  Note('setup_fail', 'CurStepChanged', What);
  Flush;
  Failure := What;
end;

{ 結束頁：有一步失敗就寫出沒有完成，不寫安裝完成 }
procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID <> wpFinished) or (Failure = '') then Exit;
  WizardForm.FinishedHeadingLabel.Caption := '安裝沒有完成';
  WizardForm.FinishedLabel.Caption := Failure + #13#10#13#10 + '安裝紀錄在 ' + ExpandConstant('{log}') + '。' + #13#10#13#10 + '再執行一次這個安裝檔可以重試。';
end;

{ 結束碼：有一步失敗就不是 0，靜默安裝（例：派送工具）才看得出沒有裝好 }
function GetCustomSetupExitCode: Integer;
begin
  Result := 0;
  if Failure <> '' then
    Result := 1;
end;

{ 檔案換好之後依序：VC++ 執行元件、資料庫、資料庫服務、資料表、平台的連線設定 }
procedure CurStepChanged(CurStep: TSetupStep);
var
  I: Integer;
  Fresh: Boolean;
  Files: TArrayOfString;
begin
  if CurStep <> ssPostInstall then Exit;

  { VC++ 執行元件：PostgreSQL 與 .NET 要用；這一版帶的每一個都跑一次靜默安裝，被移除或壞掉的會補回來 }
  WizardForm.StatusLabel.Caption := '安裝 VC++ 執行元件…';
  Files := FilesIn(ExpandConstant('{tmp}\redist'), '*.exe');
  for I := 0 to GetArrayLength(Files) - 1 do
    Note('setup', 'CurStepChanged', 'VC++ 執行元件 ' + Files[I] + ' 結束碼 ' + IntToStr(Run(ExpandConstant('{tmp}\redist\') + Files[I], '/install /quiet /norestart')));

  { 這個 PostgreSQL 版本在這台電腦還沒有資料庫：建一個，隨機密碼，只聽本機 }
  Fresh := not FileExists(DataDir + '\PG_VERSION');
  if Fresh then
  begin
    WizardForm.StatusLabel.Caption := '建立資料庫…';
    ForceDirectories(DbDir);
    Secret := NewPassword;
    SaveStringToFile(ExpandConstant('{tmp}\pw.txt'), Secret, False);
    I := Run(Bin('initdb.exe'), '-D "' + DataDir + '" -U helix --pwfile="' + ExpandConstant('{tmp}\pw.txt') + '" -E UTF8 --locale=C -A md5');
    DeleteFile(ExpandConstant('{tmp}\pw.txt'));
    if I <> 0 then
    begin
      Fail('建立資料庫失敗。');
      Exit;
    end;
    SaveStringToFile(DataDir + '\postgresql.conf', #13#10 + 'port = ' + Port + #13#10 + 'listen_addresses = ''localhost''' + #13#10, True);
    SaveStringToFile(KeyFile, Secret, False);
    { initdb 用降權的身分跑，要在它建完之後才收權限；資料庫服務用 SYSTEM 執行。只改資料夾，裡面的檔案照繼承跟著換 }
    Run(ExpandConstant('{sys}\icacls.exe'), '"' + DbDir + '" /inheritance:r /grant:r *S-1-5-32-544:(OI)(CI)F *S-1-5-18:(OI)(CI)F /Q');
    Note('setup', 'CurStepChanged', '建立資料庫，只聽本機埠 ' + Port);
  end;
  Secret := ReadText(KeyFile);

  { 擁有者與程式帳號的密碼：還沒有就各產生一組（升級上來的電腦第一次裝這一版時），之後照原樣沿用 }
  if not FileExists(OwnerFile) then
    SaveStringToFile(OwnerFile, NewPassword, False);
  if not FileExists(AppFile) then
    SaveStringToFile(AppFile, NewPassword, False);
  OwnerSecret := ReadText(OwnerFile);
  AppSecret := ReadText(AppFile);

  { 資料庫服務：每次安裝都照這一版的 PostgreSQL 與資料夾重新註冊（被刪掉、換了版本都接得回來），開機自動啟動，停掉了自己重啟 }
  WizardForm.StatusLabel.Caption := '註冊資料庫服務…';
  Run(Bin('pg_ctl.exe'), 'unregister -N ' + Service);
  if Run(Bin('pg_ctl.exe'), 'register -N ' + Service + ' -D "' + DataDir + '" -S auto -w') <> 0 then
  begin
    Fail('註冊資料庫服務失敗。');
    Exit;
  end;
  Run(ExpandConstant('{sys}\sc.exe'), 'failure ' + Service + ' reset= 86400 actions= restart/5000/restart/5000/restart/5000');
  Note('setup', 'CurStepChanged', '註冊資料庫服務 ' + Service + '，開機自動啟動');
  WizardForm.StatusLabel.Caption := '啟動資料庫服務…';
  Run(ExpandConstant('{sys}\net.exe'), 'start ' + Service);
  if Run(Bin('pg_isready.exe'), '-h localhost -p ' + Port) <> 0 then
  begin
    Fail('資料庫服務沒有啟動。');
    Exit;
  end;
  Note('setup', 'CurStepChanged', '資料庫服務已啟動');

  { 帳號：每次安裝都照 roles 建好擁有者與程式帳號、密碼對上 owner.key 與 app.key（資料表沒換也一樣，平台換成用程式帳號連） }
  WizardForm.StatusLabel.Caption := '建立資料庫帳號…';
  if (Psql(Secret, 'postgres', '-v owner_password=' + OwnerSecret + ' -f "' + ExpandConstant('{app}\database\roles\helix_owner.sql') + '"') <> 0)
    or (Psql(Secret, 'postgres', '-v app_password=' + AppSecret + ' -f "' + ExpandConstant('{app}\database\roles\helix_app.sql') + '"') <> 0) then
  begin
    Fail('建立資料庫帳號失敗。');
    Exit;
  end;
  Note('setup', 'CurStepChanged', '建立資料庫帳號：擁有者 helix_owner、程式帳號 helix_app');

  { 資料表：這台電腦記下的資料庫結構版本跟這一版不一樣（新建的庫、2.0.0 沒記過、這一版改了結構），刪掉舊的資料庫照 init.sql 重建（建庫、擁有者、權限都在 init.sql 裡）；一樣就照原樣留著 }
  if ReadText(SchemaFile) <> DatabaseVersion then
  begin
    WizardForm.StatusLabel.Caption := '建立資料表…';
    Psql(Secret, 'postgres', '-c "select pg_terminate_backend(pid) from pg_stat_activity where datname = ''helix_studio''"');
    if Psql(Secret, 'postgres', '-c "drop database if exists helix_studio"') <> 0 then
    begin
      Fail('刪除舊的資料庫 helix_studio 失敗。');
      Exit;
    end;
    if Psql(Secret, 'postgres', '-v owner_password=' + OwnerSecret + ' -v app_password=' + AppSecret + ' -f "' + ExpandConstant('{app}\database\init.sql') + '"') <> 0 then
    begin
      Fail('建立資料表失敗：init.sql。');
      Exit;
    end;
    SaveStringToFile(SchemaFile, DatabaseVersion, False);
    Note('setup', 'CurStepChanged', '照 init.sql 建立資料表：資料庫結構 ' + DatabaseVersion);
  end;

  { 平台的連線設定：每次安裝都寫一份，用程式帳號 helix_app（不是 superuser、不是擁有者）；平台開起來鎖進操作員的保險箱並刪掉明文（另一個 Windows 帳號要用，再跑一次安裝檔） }
  SaveStringToFile(ExpandConstant('{commonappdata}\') + DataFolder + '\appsettings.json',
    '{' + #13#10 +
    '  "ConnectionStrings": {' + #13#10 +
    '    "HelixStudio": "Host=localhost;Port=' + Port + ';Database=helix_studio;Username=helix_app;Password=' + AppSecret + ';Timeout=5"' + #13#10 +
    '  }' + #13#10 + '}' + #13#10, False);
  Note('setup', 'CurStepChanged', '寫入平台的連線設定');

  { 做完的每一步寫進日誌，最後一筆是安裝完成 }
  Note('setup', 'CurStepChanged', '安裝 {#AppName} {#GetStringFileInfo(Exe, "ProductVersion")} 完成');
  Flush;
end;

{ 安裝結束（裝完、被取消、換檔失敗都一樣）：換檔前停掉的資料庫服務啟動回來；服務還在跑就什麼都不做 }
procedure DeinitializeSetup;
begin
  Run(ExpandConstant('{sys}\net.exe'), 'start ' + Service);
end;

{ 移除平台：先把這次移除寫進日誌，再停掉並移除資料庫服務；資料庫的資料與密碼留著，重裝接著用 }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep <> usUninstall then Exit;
  Secret := ReadText(KeyFile);
  Note('setup', 'CurUninstallStepChanged', '移除 {#AppName} {#GetStringFileInfo(Exe, "ProductVersion")}；資料庫的資料留著');
  { 開機就以系統管理員啟動的工作：平台登記在工作排程器裡，移除平台時一併拿掉（沒登記過時 schtasks 回錯，無妨） }
  Run(ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "' + ElevationTask + '" /F');
  Note('setup', 'CurUninstallStepChanged', '移除開機就以系統管理員啟動的工作：' + ElevationTask);
  Flush;
  Run(ExpandConstant('{sys}\net.exe'), 'stop ' + Service);
  Run(ExpandConstant('{app}\pgsql\bin\pg_ctl.exe'), 'unregister -N ' + Service);
end;
