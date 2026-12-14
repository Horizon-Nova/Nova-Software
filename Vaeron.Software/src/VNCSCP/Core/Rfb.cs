using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace VNCSCP.Core;

/// <summary>跟機台上的 UltraVNC 講話：登入、列資料夾、建資料夾、刪除、一個一個上傳與下載檔案、在機台的桌面上執行一行；不開檢視器、沒有視窗</summary>
/// <remarks>協定依據：data\VNCSCP 的實測、舊版 VNCSCP 的 RfbHandshake、RfbFileTransferClient（舊版已刪，git 的 b76deee 還有），與 UltraVNC 原始碼（github.com/ultravnc/UltraVNC 的 winvnc\winvnc\vncclient.cpp、vncviewer\FileTransfer.cpp）：檔案傳輸的每一步照 UltraVNC Viewer 對機台報的那一版怎麼做。
/// 檔案的修改時間在協定裡是 UTC、只到分鐘（機台用 FileTimeToSystemTime、SystemTimeToFileTime 直接換，不換成當地時間）：上傳照 UTC 送；下載照列資料夾讀到的那一個時刻設回本機的檔。
/// UltraVNC 沒有「在機台上執行」的訊息（rfbCommand 只有建資料夾、刪除、改名）：<see cref="Run"/> 透過這條連線在機台的桌面上按鍵開「執行」視窗，機台做到哪一步用剪貼簿通知回來。
/// 出錯就擲出 <see cref="Fault"/>：只帶事實（怎麼結束、停在哪一步、系統或機台給的原文、出事的資料夾或檔案），給人看的句子由 vncscp.vncscp_note 照它寫；按了取消就以取消結束，不換成 Fault。
/// 不用計時器：連不上等 Windows 回報連線失敗才結束；連上之後每一步的逾時是這條連線本身的收送逾時（<see cref="Wait"/>）。
/// 按了取消就關掉這條連線，卡在那一步的收送跟著停下，以取消往上走。收送在背景的執行緒上等，回報（reached、sent）回到呼叫的那一方的執行緒。</remarks>
public static class Rfb
{
    /// <summary>在一條還沒連上的連線上連到機台、用 VNC 密碼登入，記下花了幾毫秒；沒登入成功就擲出 Fault</summary>
    /// <remarks>連線由呼叫的那一方用 using 拿著，成功、失敗、取消都由它關掉。</remarks>
    /// <param name="session">還沒連上的連線</param>
    /// <param name="ip">機台 IP</param>
    /// <param name="port">UltraVNC 的 Port</param>
    /// <param name="password">VNC 密碼</param>
    /// <param name="reached">每走完一步叫一次：連上、版本、驗證方式、送出密碼、登入結果</param>
    /// <param name="token">取消</param>
    public static async Task Login(Session session, string ip, int port, string password, Action reached, CancellationToken token)
    {
        var started = DateTime.UtcNow;
        using var hook = token.Register(session.Dispose);

        // 連上：等 Windows 回報；逾時是 unreachable，其他系統給的原因是 refused（帶原文）；按了取消就照取消往上走
        try
        {
            await Task.Run(() => session.Client.Connect(ip, port));
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.TimedOut)
        {
            throw new Fault("unreachable", null, null, Said(error));
        }
        catch (SocketException error)
        {
            throw new Fault("refused", null, error.Message, Said(error));
        }

        // 連上之後每一步最多等多久：這條連線自己的收送逾時
        session.Client.ReceiveTimeout = (int)Wait.TotalMilliseconds;
        session.Client.SendTimeout = (int)Wait.TotalMilliseconds;
        session.Open();
        reached();

        // 版本橫幅：照伺服器的版本回一樣的
        var banner = await Read(session, 12, token, "version", null);
        await Write(session, banner, token);
        var text = Encoding.ASCII.GetString(banner);
        var minor = int.TryParse(text.Length >= 11 ? text.Substring(8, 3) : "3", NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 3;
        reached();

        // 驗證方式：3.7 以後是一串讓用戶端挑，3.3 是伺服器直接指定；拒絕時帶伺服器給的原因原文
        if (minor >= 7)
        {
            var count = (await Read(session, 1, token, "auth", null))[0];
            if (count == 0) throw await Rejected(session, token);
            var offered = await Read(session, count, token, "auth", null);
            if (!offered.Contains(VncAuthentication)) throw new Fault("no-vnc-auth", null, string.Join(",", offered));
            await Write(session, [VncAuthentication], token);
        }
        else
        {
            var type = Number(await Read(session, 4, token, "auth", null));
            if (type == 0) throw await Rejected(session, token);
            if (type != VncAuthentication) throw new Fault("no-vnc-auth", null, $"{type}");
        }

        reached();

        // 挑戰與回應：密碼截成 8 個字元做 DES 金鑰
        var challenge = await Read(session, 16, token, "challenge", null);
        await Write(session, Respond(challenge, password), token);
        reached();

        var result = Number(await Read(session, 4, token, "result", null));
        // 登入不成：照原文記下機台回的登入結果，3.8 以後還附一段原因
        if (result != 0) throw new Fault("password", null, null, $"SecurityResult {result}" + (minor >= 8 ? $"：{await Reason(session, token)}" : string.Empty));

        session.ConnectedMs = (int)(DateTime.UtcNow - started).TotalMilliseconds;
        reached();
    }

    /// <summary>在登入好的連線上打開檔案傳輸：開工作階段、要權限、照機台報的檔案傳輸版本定下路徑與檔名的編碼；之後的送檔、列資料夾、建資料夾都在這條連線上</summary>
    /// <param name="session">登入好的連線</param>
    /// <param name="token">取消</param>
    public static async Task Open(Session session, CancellationToken token)
    {
        using var hook = token.Register(session.Dispose);

        // 開工作階段：ClientInit 共用畫面、讀 ServerInit；編碼只要 Raw，再跟 UltraVNC Viewer 一樣要 FTProtocolVersion，機台就會報它的檔案傳輸版本
        await Write(session, [1], token);
        var init = await Read(session, 24, token, "session", null);
        session.BytesPerPixel = Math.Max(1, init[4] / 8);
        session.Width = (init[0] << 8) | init[1];
        session.Height = (init[2] << 8) | init[3];
        await Skip(session, Math.Min(Number(init.AsSpan(20, 4).ToArray()), 4096), token, "session", null);
        await Write(session, [2, 0, 0, 2, .. Big(RawEncoding), .. Big(FTProtocolVersionEncoding)], token);

        // 機台送來的訊息：另一條執行緒一直收，收到多少拿多少，湊成一則才看；送檔的這一邊只管送。
        // 兩邊要同時走：機台會沒要也送來整個畫面（1920×1080 約 8 MB），它送畫面時不收檔，我們送檔時不收畫面的話就互相等到逾時
        // （2026-11-16 VM：送 200 個檔時等了 10 秒、送 40 MB 時「機台等了 10 秒還沒收下」）。收的那一邊不設逾時（機台本來就常常一陣子不說話），等回覆時各自等 10 秒
        session.Client.ReceiveTimeout = 0;
        session.Inbox = new Inbox { BytesPerPixel = session.BytesPerPixel };
        Listen(session, session.Inbox);

        // 打開檔案傳輸：跟 UltraVNC Viewer 一樣先要權限（AbortFileTransfer 帶檔案傳輸版本），等它回 FileTransferAccess；size 是 1 才開放。
        // 不能用 FileTransferRequest：那是「從機台下載一個檔」，名字空著送過去，機台那一端會進到下載的狀態，之後收大檔時 WinVNC.exe 當掉
        // （2026-11-16 VM：UltraVNC 1.8.3 與 1.2.4 都是 0xc0000005，40 MB 送到 1～10 MB 就斷；改成要權限之後 40 MB 完整收到）
        // 機台的檔案傳輸版本比權限先到：UltraVNC 收了 SetEncodings，在讀下一則（這一則要權限）之前就送出 FileTransferProtocolVersion（winvnc 的 vncclient.cpp，need_ft_version_msg）；不報版本的舊機台當成 2
        await Write(session, Compose(AbortFileTransfer, FileTransferVersion, 0, null), token);
        var version = 2;
        var access = await Until(session, session.Inbox, message => message.ContentType is FileTransferAccess or FileTransferProtocolVersion, token, "session", null);

        while (access.ContentType == FileTransferProtocolVersion)
        {
            version = access.ContentParam;
            access = await Until(session, session.Inbox, message => message.ContentType is FileTransferAccess or FileTransferProtocolVersion, token, "session", null);
        }

        if (access.Size != 1) throw new Fault("refused-file", "session", "檔案傳輸（UltraVNC 的設定沒有開放）", $"FileTransferAccess {access.Size}");

        // 路徑與檔名的編碼照機台報的版本，跟 UltraVNC Viewer 一樣（vncviewer 的 FileTransfer.cpp，m_fServerSupportsUnicode）：
        // 4 以後（UltraVNC 1.7.1.9 起）機台用 UTF-8 解；之前的機台用它自己的系統字碼頁解（CreateFileA），Viewer 送的是自己的系統字碼頁（CP_ACP）
        session.Version = version;
        session.Names = version >= Utf8Version ? Utf8 : CodePagesEncodingProvider.Instance.GetEncoding((int)GetACP()) ?? Encoding.GetEncoding((int)GetACP());

        // 版本 3 以後跟 Viewer 一樣說「檔案傳輸開著」：這段期間機台一直用登入桌面的使用者身分寫檔
        if (version >= SessionVersion) await Write(session, Compose(FileTransferSessionStart, 0, 0, null), token);
        session.Sharing = true;
    }

    /// <summary>在打開了檔案傳輸的連線上，把一批檔送到遠端資料夾；子資料夾先建，再一個一個送；每送一塊回報累計送了多少位元組，每個檔結束回報它的結果</summary>
    /// <remarks>送到哪一個資料夾、先建哪些資料夾由 vw_vncscp 算好（send_root、send_dirs）。機台建不出的檔（FileAcceptHeader 回 -1）跳過，其他照送，全部試過之後以 cannot-create 結束（帶第一個建不出的檔與機台回的檔名）；
    /// 送到一半斷線、取消照原樣往上走；往上走之前那個檔已經送了一點，就先回報它送到一半（cut，送到的位元組是這個檔實際送出的）。</remarks>
    /// <param name="session">打開了檔案傳輸的連線</param>
    /// <param name="files">要送的檔：本機完整路徑與它在遠端資料夾底下的相對路徑</param>
    /// <param name="root">送到哪一個資料夾，以 \ 結尾</param>
    /// <param name="folders">先建的每一個資料夾，從淺到深；已經有的伺服器回失敗，不影響</param>
    /// <param name="sent">每送一塊就回報一次累計位元組</param>
    /// <param name="put">每個檔結束回報一次：相對路徑、送到的位元組、ok、cannot-create 或 cut、機台回的檔名（建不出時）</param>
    /// <param name="token">取消</param>
    public static async Task Send(Session session, IReadOnlyList<(string Local, string Relative)> files, string root, IReadOnlyList<string> folders, Action<long> sent, Action<Put> put, CancellationToken token)
    {
        using var hook = token.Register(session.Dispose);
        var inbox = session.Inbox!;
        var names = session.Names;
        var total = 0L;
        Put? first = null;

        // 遠端資料夾本身與每一層子資料夾：從淺到深各建一次
        foreach (var folder in folders)
        {
            await Write(session, Compose(Command, DirCreate, 0, names.GetBytes(folder + "\0")), token);
            await Until(session, inbox, message => message.ContentType == CommandReturn, token, "mkdir", folder);
        }

        // 一個一個送：提出、等接受、分塊送、結束標記；建不出的跳過
        foreach (var (local, relative) in files)
        {
            var info = new FileInfo(local);
            // 修改時間照 UTC 送：機台直接把它當 UTC 設回檔案（送當地時間的話，機台上會差一個時區）
            var stamp = info.LastWriteTimeUtc.ToString(Stamp, CultureInfo.InvariantCulture);
            var offer = Compose(FileTransferOffer, 0, (uint)info.Length, names.GetBytes($"{root + relative},{stamp}"))
                .Concat(Big((uint)(info.Length >> 32)))
                .ToArray();

            await Write(session, offer, token);

            // 機台回接受與它要建的檔名（暫存名稱 !UVNCPFT-…），建不出時大小是 -1
            var reply = await Until(session, inbox, message => message.ContentType is FileAcceptHeader or FileTransferRequest, token, "offer", root + relative);
            if (reply.ContentType != FileAcceptHeader) throw new Fault("refused-file", "offer", root + relative, $"FileTransferRequest {reply.ContentParam}");

            if (reply.Size == CannotCreate)
            {
                var echo = names.GetString(reply.Data).TrimEnd('\0');
                var skipped = new Put(relative, info.Length, 0, "cannot-create", echo, root + relative);
                first ??= skipped;
                put(skipped);
                continue;
            }

            // 分塊送；停在半路（取消、斷線、機台中止）時這個檔已經送了一點，就先回報它送到一半，再照原樣往上走
            var before = total;

            try
            {
                await using var file = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, Block, true);
                var buffer = new byte[Block];
                int count;

                while ((count = await file.ReadAsync(buffer, token)) > 0)
                {
                    await Write(session, Compose(FilePacket, 0, 0, buffer.AsSpan(0, count).ToArray()), token);
                    total += count;
                    sent(total);

                    // 機台在收的途中送來的：要中止就停；連線斷了就照斷了結束；其他的不用看
                    Check(inbox, null, token, "send", root + relative);
                }

                await Write(session, Compose(EndOfFile, 0, 0, null), token);
            }
            catch (Exception) when (total > before)
            {
                put(new Put(relative, info.Length, total - before, "cut", null, root + relative));
                throw;
            }

            put(new Put(relative, info.Length, info.Length, "ok", null, root + relative));
        }

        // 送完：跟 Viewer 關掉檔案傳輸時一樣說一聲；有檔建不出就以建不出結束
        if (session.Version >= SessionVersion) await Write(session, Compose(FileTransferSessionEnd, 0, 0, null), token);
        if (first is not null) throw new Fault("cannot-create", "offer", first.Remote, first.Reply);
    }

    /// <summary>在打開了檔案傳輸的連線上列出一個資料夾（空字串是磁碟清單）：每一項的名稱、是不是資料夾、大小、修改時間；列不出以 list 結束（帶機台回的代碼）</summary>
    /// <remarks>跟 UltraVNC Viewer 一樣：磁碟清單是 rfbRDrivesList；資料夾是 rfbRDirContent，機台報的檔案傳輸版本 4 以後多要 Unicode（rfbRDirContentUnicode，每一項是 WIN32_FIND_DATAW，名稱 UTF-16），
    /// 之前是 WIN32_FIND_DATA（名稱是機台的系統字碼頁）。機台先回那個資料夾的完整路徑，接著一項一則，最後一則內容是空的；讀不到時第一則就是空的（舊版 rfbADirectory，新版 rfbADirInaccessible）。</remarks>
    /// <param name="session">打開了檔案傳輸的連線</param>
    /// <param name="dir">機台上的資料夾，以 \ 結尾；空字串是磁碟清單</param>
    /// <param name="token">取消</param>
    public static async Task<List<Entry>> List(Session session, string dir, CancellationToken token)
    {
        using var hook = token.Register(session.Dispose);
        var inbox = session.Inbox!;
        var unicode = session.Version >= Utf8Version;

        // 磁碟清單：「C:l\0D:f\0…」，每一個磁碟 4 個位元組
        if (dir.Length == 0)
        {
            await Write(session, Compose(DirContentRequest, DrivesList, 0, null), token);
            var drives = await Until(session, inbox, message => message.ContentType == DirPacket, token, "list", dir);

            return [.. Encoding.ASCII.GetString(drives.Data).Split('\0')
                .Where(one => one.Length >= 2 && one[1] == ':')
                .Select(one => new Entry($"{one[0]}:\\", true, true, null, null))];
        }

        // 資料夾：先回完整路徑，空的就是讀不到
        await Write(session, Compose(DirContentRequest, (ushort)(DirContent | (unicode ? DirContentUnicode : 0)), 0, session.Names.GetBytes(dir)), token);
        var head = await Until(session, inbox, message => message.ContentType == DirPacket, token, "list", dir);
        if ((head.ContentParam & ~DirUnicode) == DirInaccessible || head.Length == 0) throw new Fault("list", "list", dir, (head.ContentParam & ~DirUnicode) == DirInaccessible ? "rfbADirInaccessible" : "rfbADirectory（長度 0）");

        // 每一項：WIN32_FIND_DATA 的前 44 個位元組（屬性、時間、大小）接著名稱；最後一則內容是空的
        var entries = new List<Entry>();

        while (true)
        {
            var one = await Until(session, inbox, message => message.ContentType == DirPacket, token, "list", dir);
            if (one.Length == 0 || one.Data.Length < 44) break;

            var data = one.Data;
            var attributes = BitConverter.ToUInt32(data, 0);
            var written = BitConverter.ToInt64(data, 20);
            var size = ((long)BitConverter.ToUInt32(data, 28) << 32) | BitConverter.ToUInt32(data, 32);
            var wide = (one.ContentParam & DirUnicode) != 0;
            var name = wide ? Encoding.Unicode.GetString(data, 44, data.Length - 44) : session.Names.GetString(data, 44, data.Length - 44);
            name = name.Split('\0')[0];
            var folder = (attributes & 0x10) != 0;

            if (name is "." or "..") continue;
            entries.Add(new Entry(name, folder, false, folder ? null : size, written > 0 ? DateTime.FromFileTimeUtc(written) : null, (attributes & 0x400) != 0));
        }

        return entries;
    }

    /// <summary>在打開了檔案傳輸的連線上建一個資料夾；機台建不出（CommandReturn 回 -1）以 mkdir 結束，帶機台回的名稱</summary>
    /// <param name="session">打開了檔案傳輸的連線</param>
    /// <param name="dir">要建的資料夾的完整路徑（不以 \ 結尾）</param>
    /// <param name="token">取消</param>
    public static async Task MakeDir(Session session, string dir, CancellationToken token)
    {
        using var hook = token.Register(session.Dispose);

        await Write(session, Compose(Command, DirCreate, 0, session.Names.GetBytes(dir + "\0")), token);
        var reply = await Until(session, session.Inbox!, message => message.ContentType == CommandReturn, token, "mkdir", dir);

        if (reply.Size == CannotCreate) throw new Fault("mkdir", "mkdir", dir, session.Names.GetString(reply.Data).TrimEnd('\0'));
    }

    /// <summary>在打開了檔案傳輸的連線上，把一個資料夾底下（含子資料夾）的每一項列出來：每一項的名稱是從那個資料夾起的相對路徑</summary>
    /// <remarks>下載一個資料夾之前用它知道裡面有哪些檔、要先建哪些資料夾。連結到別處的資料夾（重新分析點）只列它本身、不走進去，才不會繞圈。
    /// 那個資料夾本身列不出就以 list 結束；底下某一層列不出就跳過那一層，其他照列。</remarks>
    /// <param name="session">打開了檔案傳輸的連線</param>
    /// <param name="dir">機台上的資料夾，以 \ 結尾</param>
    /// <param name="token">取消</param>
    public static async Task<List<Entry>> Tree(Session session, string dir, CancellationToken token)
    {
        var found = new List<Entry>();
        var waiting = new Queue<string>();
        waiting.Enqueue(string.Empty);

        // 一層一層列：資料夾記下來、排進去等著列；檔案記下來
        while (waiting.Count > 0)
        {
            var under = waiting.Dequeue();
            List<Entry> inside;

            try
            {
                inside = await List(session, dir + under, token);
            }
            catch (Fault fault) when (fault.Outcome == "list" && under.Length > 0)
            {
                continue;
            }

            foreach (var one in inside)
            {
                found.Add(one with { Name = under + one.Name });
                if (one.Folder && !one.Link) waiting.Enqueue(under + one.Name + "\\");
            }
        }

        return found;
    }

    /// <summary>在打開了檔案傳輸的連線上，把機台上的一批檔一個一個下載到本機；每收一塊回報累計收了多少位元組，每個檔結束回報它的結果</summary>
    /// <remarks>跟 UltraVNC Viewer 一樣：提出要哪一個檔（rfbFileTransferRequest，內容不壓縮），機台回檔頭（大小與修改時間；開不了那個檔時大小是 -1），回它「可以送了」，機台一塊一塊送，最後是結束或中止。
    /// 每個檔先寫成旁邊的暫存檔，收完才換成它的名字、設回機台上的修改時間：收到一半停了不會留下半個檔，本機原本同名的檔也不會壞。
    /// 機台開不了的檔（missing）、機台中止的檔（aborted）、本機寫不進去的檔（cannot-write）跳過，其他照下載；斷線、取消照原樣往上走，往上走之前那個檔已經收了一點，就先回報它收到一半（cut）。</remarks>
    /// <param name="session">打開了檔案傳輸的連線</param>
    /// <param name="files">要下載的檔：機台上的完整路徑、本機要存成的完整路徑、相對路徑、列資料夾時讀到的修改時間</param>
    /// <param name="folders">先在本機建的每一個資料夾（空的資料夾也要有）</param>
    /// <param name="got">每收一塊就回報一次累計位元組</param>
    /// <param name="done">每個檔結束回報一次</param>
    /// <param name="token">取消</param>
    public static async Task Receive(Session session, IReadOnlyList<Want> files, IReadOnlyList<string> folders, Action<long> got, Action<Got> done, CancellationToken token)
    {
        using var hook = token.Register(session.Dispose);
        var inbox = session.Inbox!;
        var names = session.Names;
        var total = 0L;

        // 本機的資料夾先建好
        foreach (var folder in folders)
        {
            Directory.CreateDirectory(folder);
        }

        // 一個一個下載：提出、等檔頭、回可以送了、一塊一塊收、結束
        foreach (var want in files)
        {
            await Write(session, Compose(FileTransferRequest, 0, Uncompressed, names.GetBytes(want.Remote)), token);

            // 機台回檔頭：檔名後面接「,月/日/年 時:分」（UTC）；開不了那個檔時大小的高低位都是 -1
            var head = await Until(session, inbox, message => message.ContentType == FileHeader, token, "request", want.Remote);

            if (head.Size == CannotCreate && head.High == CannotCreate)
            {
                done(new Got(want.Relative, 0, 0, "missing", "rfbFileHeader -1", want.Remote));
                continue;
            }

            var bytes = ((long)head.High << 32) | head.Size;
            var told = names.GetString(head.Data);
            var comma = told.LastIndexOf(',');
            DateTime? stamped = comma >= 0 && DateTime.TryParseExact(told[(comma + 1)..].Trim('\0', ' '), Stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : null;

            // 本機的暫存檔開不了（例：沒有權限、路徑太長）：跟機台說不收這個檔，跳過它
            var part = want.Local + PartSuffix;
            FileStream file;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(want.Local)!);
                file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, Block, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                await Write(session, Compose(FileHeader, 0, CannotCreate, null), token);
                done(new Got(want.Relative, bytes, 0, "cannot-write", error.Message, want.Remote));
                continue;
            }

            // 一塊一塊收；停在半路（取消、斷線）時這個檔已經收了一點，就先回報它收到一半，暫存檔拿掉，再照原樣往上走
            var before = total;
            var ended = "ok";

            try
            {
                await using (file)
                {
                    await Write(session, Compose(FileHeader, 0, head.Size, null), token);

                    while (true)
                    {
                        var piece = await Until(session, inbox, message => message.ContentType is FilePacket or EndOfFile or AbortFileTransfer, token, "receive", want.Remote);

                        if (piece.ContentType == EndOfFile) break;

                        if (piece.ContentType == AbortFileTransfer)
                        {
                            ended = "aborted";
                            break;
                        }

                        var data = piece.Size == Zipped ? Inflate(piece.Data) : piece.Data;
                        await file.WriteAsync(data, token);
                        total += data.Length;
                        got(total);
                    }
                }
            }
            catch (Exception)
            {
                File.Delete(part);
                if (total > before) done(new Got(want.Relative, bytes, total - before, "cut", null, want.Remote));
                throw;
            }

            // 機台中止了這個檔：暫存檔拿掉，跳過它
            if (ended != "ok")
            {
                File.Delete(part);
                done(new Got(want.Relative, bytes, total - before, ended, "rfbAbortFileTransfer", want.Remote));
                continue;
            }

            // 收完：設回機台上的修改時間（列資料夾讀到的那一個；沒有就照檔頭寫的，只到分鐘），換成它的名字（本機同名的檔這時才蓋掉）
            try
            {
                if ((want.Written ?? stamped) is { } written) File.SetLastWriteTimeUtc(part, written);
                File.Move(part, want.Local, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                File.Delete(part);
                done(new Got(want.Relative, bytes, total - before, "cannot-write", error.Message, want.Remote));
                continue;
            }

            done(new Got(want.Relative, bytes, total - before, "ok", null, want.Remote));
        }
    }

    /// <summary>在打開了檔案傳輸的連線上刪掉機台上的一個檔或一個資料夾（連裡面的東西）；機台刪不掉（CommandReturn 回 -1）以 delete 結束</summary>
    /// <param name="session">打開了檔案傳輸的連線</param>
    /// <param name="path">機台上的完整路徑（資料夾不以 \ 結尾）</param>
    /// <param name="token">取消</param>
    public static async Task Remove(Session session, string path, CancellationToken token)
    {
        using var hook = token.Register(session.Dispose);

        await Write(session, Compose(Command, FileDelete, 0, session.Names.GetBytes(path + "\0")), token);
        var reply = await Until(session, session.Inbox!, message => message.ContentType == CommandReturn, token, "delete", path);

        if (reply.Size == CannotCreate) throw new Fault("delete", "delete", path, session.Names.GetString(reply.Data).TrimEnd('\0'));
    }

    /// <summary>在打開了檔案傳輸的連線上，請機台的桌面執行一行：開「執行」視窗、貼上那一行、按 Enter；等機台說開始了、做完了才回來</summary>
    /// <remarks>UltraVNC 沒有執行的訊息，只能照人在機台前面的做法：按 Windows＋R 開「執行」視窗，那一行先放進機台的剪貼簿再按 Ctrl＋V 貼上（不一個字一個字打：機台的輸入法在中文模式時字母會被它吃掉），按 Enter。
    /// 每一步都等機台送來的事件，不自己數時間。按鍵送得太早會落到原本在最前面的視窗，所以看著機台螢幕左下角那一塊（Windows 把「執行」視窗開在主螢幕工作區的左下角），照這三件事依序發生才往下做：
    /// 一、按了 Windows＋R 之後那一塊冒出一個視窗那麼大的變化；二、那個視窗裡有游標在閃（鍵盤對著它的輸入框）；三、貼上之後游標那一列出現一行字那麼寬的變化。三件都看到才按 Enter。
    /// 執行的那個檔自己把 <paramref name="started"/>、<paramref name="finished"/> 放進機台的剪貼簿，UltraVNC 把剪貼簿的字送過來（rfbServerCutText）就是通知。
    /// 每一步最多等這條連線的那一步（10 秒）：等不到是 no-desktop（機台的桌面沒有照預期反應：被別的視窗擋住、Windows＋R 被停用、游標不閃、主螢幕不在最左邊、剪貼簿被關掉），視窗已經出來的話先按 Esc 關掉；
    /// 開始之後等做完不限時間。檔案傳輸開著時 UltraVNC 不送剪貼簿，所以先說「檔案傳輸關了」，做完再說「開著」。
    /// 機台的剪貼簿會被換成那一行與那兩句；UltraVNC 連線時機台的桌布會暫時不顯示。實測：UltraVNC 1.8.3（2026-12-14，Windows 11，注音輸入法中文模式）。</remarks>
    /// <param name="session">打開了檔案傳輸的連線</param>
    /// <param name="line">貼進「執行」視窗的那一行（只能有英數與符號）</param>
    /// <param name="started">機台開始做時放進剪貼簿的那一句</param>
    /// <param name="finished">機台做完時放進剪貼簿的那一句</param>
    /// <param name="began">機台說開始了時叫一次</param>
    /// <param name="stop">中斷正在跑的那一行（對機台按 Ctrl＋C），接著等它說做完</param>
    /// <param name="token">取消：關掉連線，不等了</param>
    public static async Task Run(Session session, string line, string started, string finished, Action began, CancellationToken stop, CancellationToken token)
    {
        using var hook = token.Register(session.Dispose);
        var inbox = session.Inbox!;
        using var wake = stop.Register(() => inbox.Arrived.Release());
        var seen = new List<string>();

        // 檔案傳輸先關：關著機台才送剪貼簿過來
        if (session.Sharing && session.Version >= SessionVersion) await Write(session, Compose(FileTransferSessionEnd, 0, 0, null), token);
        session.Sharing = false;

        // 那一行放進機台的剪貼簿
        var text = Encoding.ASCII.GetBytes(line);
        await Write(session, [ClientCutText, 0, 0, 0, .. Big((uint)text.Length), .. text], token);

        // 看機台螢幕左下角那一塊（「執行」視窗出現的地方）：先整塊要一次，收下它現在的樣子
        var wide = Math.Min(session.Width, RunWide);
        var high = Math.Min(session.Height, RunHigh);
        var top = session.Height - high;
        var patch = new Patch(0, top, wide, high, session.BytesPerPixel);
        byte[] corner = [UpdateRequest, 1, 0, 0, (byte)(top >> 8), (byte)top, (byte)(wide >> 8), (byte)wide, (byte)(high >> 8), (byte)high];
        byte[] whole = [UpdateRequest, 0, .. corner.AsSpan(2)];

        lock (inbox)
        {
            inbox.Watch = patch;
            inbox.Cuts.Clear();
        }

        await Write(session, whole, token);
        await Await(inbox, () => patch.Based, Wait, token, "run-open", line);

        // 等那一塊出現要的變化：每收完一則更新看一次從上次看過之後變了的範圍，是要的就回去；不是就再要一次那一塊（只要有變的）、接著等。
        // 機台回一則才再要一則：UltraVNC 有時用手上還沒送的一則回掉剛提出的要求，不再要就等不到後面的變化。這一步（10 秒）等不到是 no-desktop
        long turns;

        lock (inbox)
        {
            turns = patch.Turns;
            patch.Forget();
        }

        async Task<(int Left, int Top, int Right, int Bottom)> Shown(Func<(int Left, int Top, int Right, int Bottom), bool> wanted, string step)
        {
            var limit = DateTime.UtcNow + Wait;

            while (true)
            {
                var left = limit - DateTime.UtcNow;

                try
                {
                    if (left <= TimeSpan.Zero) throw new Fault("stalled", step, line);
                    await Await(inbox, () => patch.Turns > turns, left, token, step, line);
                }
                catch (Fault fault) when (fault.Outcome == "stalled")
                {
                    throw new Fault("no-desktop", step, line);
                }

                (int Left, int Top, int Right, int Bottom)? box;

                lock (inbox)
                {
                    turns = patch.Turns;
                    box = patch.Changed;
                    patch.Forget();
                }

                await Write(session, corner, token);

                if (box is { } changed && wanted(changed)) return changed;
            }
        }

        // 按 Windows＋R，等那一塊裡冒出一個視窗那麼大的變化（「執行」視窗出來了）；小的變化（例：工作列的圖示）不算，接著等

        await Write(session, [.. Key(KeyWin, true), .. Key('r', true), .. Key('r', false), .. Key(KeyWin, false), .. corner], token);
        var dialog = await Shown(box => box.Right - box.Left >= DialogWide && box.Bottom - box.Top >= DialogHigh, "run-open");

        try
        {
            // 等那個視窗裡的游標閃一下（一條細細的直線）：游標在閃，鍵盤就是對著那個視窗的輸入框；視窗還在長出來的大變化算進視窗的範圍
            var caret = await Shown(box =>
            {
                var grown = box.Right - box.Left >= DialogWide && box.Bottom - box.Top >= DialogHigh;
                if (grown) dialog = (Math.Min(dialog.Left, box.Left), Math.Min(dialog.Top, box.Top), Math.Max(dialog.Right, box.Right), Math.Max(dialog.Bottom, box.Bottom));
                return box.Right - box.Left < CaretWide && box.Bottom - box.Top is >= CaretLow and <= CaretHigh
                    && box.Left >= dialog.Left && box.Right <= dialog.Right && box.Top >= dialog.Top && box.Bottom <= dialog.Bottom;
            }, "run-open");

            // 貼上那一行，等游標那一列出現一行字那麼寬的變化（貼進去了）才按 Enter：字沒有出現在那一列就不按
            await Write(session, [.. Key(KeyControl, true), .. Key('v', true), .. Key('v', false), .. Key(KeyControl, false), .. corner], token);
            await Shown(box => box.Right - box.Left >= PastedWide && box.Top >= caret.Top - CaretWide && box.Bottom <= caret.Bottom + CaretWide, "run-paste");
            await Write(session, [.. Key(KeyEnter, true), .. Key(KeyEnter, false)], token);
        }
        catch (Fault fault) when (fault.Outcome == "no-desktop")
        {
            // 視窗出來了卻沒辦法在裡面打字：把它關掉（Esc），不留在機台的畫面上
            await Write(session, [.. Key(KeyEscape, true), .. Key(KeyEscape, false)], token);
            throw;
        }

        lock (inbox)
        {
            inbox.Watch = null;
        }

        // 等機台說開始了（做得很快的只會收到做完的那一句）
        bool Said(string wanted)
        {
            while (inbox.Cuts.TryDequeue(out var cut)) seen.Add(cut);
            return seen.Any(one => one.Contains(wanted, StringComparison.Ordinal));
        }

        try
        {
            await Await(inbox, () => Said(started) || Said(finished), Wait, token, "run-start", line);
        }
        catch (Fault fault) when (fault.Outcome == "stalled")
        {
            throw new Fault("no-desktop", "run-start", line);
        }

        began();

        // 等機台說做完了：不限時間。使用者要中斷（stop）就對機台按一次 Ctrl＋C（那時在最前面的是剛開的命令列視窗），指令被中斷後機台照樣說做完了
        var pressed = false;

        while (true)
        {
            await Await(inbox, () => Said(finished) || (stop.IsCancellationRequested && !pressed), null, token, "run-done", line);

            if (Said(finished)) break;

            pressed = true;
            await Write(session, [.. Key(KeyControl, true), .. Key('c', true), .. Key('c', false), .. Key(KeyControl, false)], token);
        }

        // 檔案傳輸再開：接著要下載結果
        if (session.Version >= SessionVersion) await Write(session, Compose(FileTransferSessionStart, 0, 0, null), token);
        session.Sharing = true;
    }

    /// <summary>到一台機台的一條連線：先建出來交給 Login 連上、登入，Open 打開檔案傳輸，用完就關；按了取消時也由它關掉</summary>
    public sealed class Session : IDisposable
    {
        /// <summary>底下的 TCP 連線</summary>
        public TcpClient Client { get; } = new();

        /// <summary>這條連線的資料流；連上之後才有</summary>
        public NetworkStream Stream { get; private set; } = null!;

        /// <summary>從開始連線到登入成功花了幾毫秒</summary>
        public int ConnectedMs { get; set; }

        /// <summary>每像素幾位元組：略過畫面更新時要用</summary>
        public int BytesPerPixel { get; set; } = 4;

        /// <summary>機台報的檔案傳輸版本（UltraVNC 的 FT_PROTO_VERSION）；Open 之後才有</summary>
        public int Version { get; internal set; }

        /// <summary>遠端路徑與檔名的編碼：照機台報的版本是 UTF-8 或這一台電腦的系統字碼頁；Open 之後才有</summary>
        public Encoding Names { get; internal set; } = Utf8;

        /// <summary>機台送來、湊成一則一則的訊息；Open 之後才有</summary>
        internal Inbox? Inbox { get; set; }

        /// <summary>機台畫面的寬（像素）；Open 之後才有</summary>
        public int Width { get; internal set; }

        /// <summary>機台畫面的高（像素）；Open 之後才有</summary>
        public int Height { get; internal set; }

        /// <summary>跟機台說過「檔案傳輸開著」：這段期間機台不送剪貼簿過來</summary>
        internal bool Sharing { get; set; }

        /// <summary>連上之後拿出資料流</summary>
        public NetworkStream Open() => Stream = Client.GetStream();

        /// <summary>關掉連線；關過再關不會怎樣。收的那一條執行緒在等看的那一邊拿走訊息的話，叫醒它讓它結束</summary>
        public void Dispose()
        {
            if (Inbox is { } inbox)
            {
                lock (inbox)
                {
                    inbox.Closed = true;
                    Monitor.PulseAll(inbox);
                }
            }

            Client.Dispose();
        }
    }

    /// <summary>UltraVNC 收檔時先寫成這個開頭的暫存名稱，收完才改成原名；改不過去時暫存檔留在機台上</summary>
    public const string Partial = "!UVNCPFT-";

    /// <summary>送出的一個檔的結果</summary>
    /// <param name="Relative">在遠端資料夾底下的相對路徑</param>
    /// <param name="Bytes">這個檔多大</param>
    /// <param name="Sent">送到了幾個位元組</param>
    /// <param name="Outcome">ok 送到了；cannot-create 機台建不出（跳過）</param>
    /// <param name="Reply">建不出時機台回的檔名（它要建的暫存名稱）；送到了是 null</param>
    /// <param name="Remote">機台上的完整路徑</param>
    public sealed record Put(string Relative, long Bytes, long Sent, string Outcome, string? Reply, string Remote);

    /// <summary>機台上一個資料夾裡的一項，或磁碟清單裡的一個磁碟</summary>
    /// <param name="Name">名稱；磁碟是「C:\」</param>
    /// <param name="Folder">是資料夾（磁碟也算）</param>
    /// <param name="Drive">是磁碟</param>
    /// <param name="Size">檔案大小；資料夾、磁碟是 null</param>
    /// <param name="Written">修改時間（UTC）；磁碟是 null</param>
    /// <param name="Link">是連結到別處的資料夾或檔（重新分析點）</param>
    public sealed record Entry(string Name, bool Folder, bool Drive, long? Size, DateTime? Written, bool Link = false);

    /// <summary>要下載的一個檔</summary>
    /// <param name="Remote">機台上的完整路徑</param>
    /// <param name="Local">本機要存成的完整路徑</param>
    /// <param name="Relative">從勾選的那一項起的相對路徑（紀錄照它寫）</param>
    /// <param name="Written">列資料夾時讀到的修改時間（UTC）；沒有是 null</param>
    public sealed record Want(string Remote, string Local, string Relative, DateTime? Written);

    /// <summary>下載的一個檔的結果</summary>
    /// <param name="Relative">從勾選的那一項起的相對路徑</param>
    /// <param name="Bytes">這個檔多大（機台回的；開不了是 0）</param>
    /// <param name="Received">收到了幾個位元組</param>
    /// <param name="Outcome">ok 下載到了；missing 機台開不了這個檔；aborted 機台中止；cannot-write 本機寫不進去；cut 收到一半停了</param>
    /// <param name="Reply">機台回的代碼，或本機寫不進去時系統給的原因；下載到了是 null</param>
    /// <param name="Remote">機台上的完整路徑</param>
    public sealed record Got(string Relative, long Bytes, long Received, string Outcome, string? Reply, string Remote);

    /// <summary>沒成功的那一次的事實：怎麼結束、停在哪一步、跟著的原文或對象、收到的回覆；句子由 vncscp.vncscp_note 照它寫</summary>
    /// <param name="outcome">怎麼結束的，代碼見 vncscp.outcome 的說明</param>
    /// <param name="step">停在哪一步，代碼見 vncscp.step 的說明；登入以前的結束不寫</param>
    /// <param name="detail">系統或機台給的原文，或出事的那個資料夾、檔案</param>
    /// <param name="reply">收到的回覆原文：Windows 回報的錯誤訊息（含代碼）、UltraVNC 給的原因字或回的代碼、建不出時它回的檔名；沒有是 null</param>
    public sealed class Fault(string outcome, string? step = null, string? detail = null, string? reply = null) : IOException(outcome)
    {
        /// <summary>怎麼結束的</summary>
        public string Outcome { get; } = outcome;

        /// <summary>停在哪一步；沒有是 null</summary>
        public string? Step { get; } = step;

        /// <summary>系統或機台給的原文，或出事的那個資料夾、檔案；沒有是 null</summary>
        public string? Detail { get; } = detail;

        /// <summary>收到的回覆原文；沒有是 null</summary>
        public string? Reply { get; } = reply;
    }

    #region 協定

    /// <summary>等到要的那一則檔案傳輸訊息：收的那一條執行緒每湊好一則就叫醒這裡；10 秒都沒等到是 stalled（照這一步、這個對象）</summary>
    /// <param name="step">在等哪一步</param>
    /// <param name="subject">那一步在等哪一個資料夾或檔案</param>
    private static async Task<Message> Until(Session session, Inbox inbox, Func<Message, bool> wanted, CancellationToken token, string step, string? subject)
    {
        while (true)
        {
            if (Check(inbox, wanted, token, step, subject) is { } found) return found;

            try
            {
                if (!await inbox.Arrived.WaitAsync(Wait, token)) throw new Fault("stalled", step, subject);
            }
            catch (OperationCanceledException)
            {
                throw new OperationCanceledException(token);
            }
        }
    }

    /// <summary>看收進來、湊好的訊息：機台要中止是 aborted；收的那一邊斷了是 closed（照這一步、這個對象）；有要的那一則就拿出來，其他的丟掉</summary>
    /// <param name="wanted">要的那一則；null 是只看有沒有出事</param>
    private static Message? Check(Inbox inbox, Func<Message, bool>? wanted, CancellationToken token, string step, string? subject)
    {
        lock (inbox)
        {
            while (inbox.Ready.TryDequeue(out var message))
            {
                // 收了一則：收的那一條執行緒可以接著收
                Monitor.PulseAll(inbox);

                if (wanted?.Invoke(message) == true) return message;
                if (message.ContentType == AbortFileTransfer) throw new Fault("aborted", step, Utf8.GetString(message.Data).TrimEnd('\0'));
            }

            token.ThrowIfCancellationRequested();
            return inbox.Failed switch
            {
                null => null,
                Fault { Outcome: "odd-encoding" or "odd-message" } fault => throw fault,
                { InnerException: SocketException socket } => throw new Fault("closed", step, subject, Said(socket)),
                _ => throw new Fault("closed", step, subject),
            };
        }
    }

    /// <summary>另一條執行緒：一直收機台送來的位元組、湊成一則一則，湊好就叫醒在等的那一邊；連線關掉（送完、取消、機台斷了）就停，記下為什麼</summary>
    private static void Listen(Session session, Inbox inbox) =>
        new Thread(() =>
        {
            var buffer = new byte[65536];
            try
            {
                while (true)
                {
                    var got = session.Stream.Read(buffer, 0, buffer.Length);
                    if (got == 0) throw new Fault("closed");

                    lock (inbox)
                    {
                        inbox.Held.AddRange(buffer.AsSpan(0, got).ToArray());
                        Parse(inbox);
                    }

                    inbox.Arrived.Release();

                    // 下載大檔時機台送得比本機寫得快：湊好還沒看的超過一批就先不收，等看的那一邊拿走（連線關了也放行）
                    lock (inbox)
                    {
                        while (inbox.Ready.Count > Backlog && !inbox.Closed) Monitor.Wait(inbox);
                    }
                }
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
            {
                lock (inbox)
                {
                    inbox.Failed = error;
                }

                inbox.Arrived.Release();
            }
        }) { IsBackground = true, Name = "VNCSCP.Listen" }.Start();

    /// <summary>從收到的位元組湊出完整的訊息：檔案傳輸的放進 Ready；畫面更新的像素、剪貼簿的字照長度丟掉（還沒到的記著，到了再丟）；鈴聲、保持連線只有一個位元組</summary>
    private static void Parse(Inbox inbox)
    {
        var held = inbox.Held;

        while (true)
        {
            // 正在丟的那一段：到了多少丟多少
            var drop = (int)Math.Min(inbox.Skip, held.Count);
            held.RemoveRange(0, drop);
            inbox.Skip -= drop;
            if (inbox.Skip > 0) return;

            // 畫面更新還沒讀完的那幾塊：一塊 12 個位元組的頭（x、y、寬、高、編碼），後面照寬高丟
            if (inbox.Rects > 0)
            {
                if (held.Count < 12) return;
                var width = (held[4] << 8) | held[5];
                var height = (held[6] << 8) | held[7];
                var encoding = Number([.. held.GetRange(8, 4)]);
                var left = (held[0] << 8) | held[1];
                var top = (held[2] << 8) | held[3];
                var bytes = encoding == 0 ? (long)width * height * inbox.BytesPerPixel : encoding == 1 ? 4 : throw new Fault("odd-encoding", null, $"{encoding}");

                // 碰到 Run 要看的那一塊的：整個矩形到齊了，把落在那一塊裡的部分拿來跟上一次的比，記下哪裡變了；其他的照長度丟掉
                if (inbox.Watch is { } watch && encoding == 0 && watch.Meets(left, top, width, height))
                {
                    if (held.Count < 12 + bytes) return;
                    watch.Take(left, top, width, height, held, 12, inbox.BytesPerPixel);
                    held.RemoveRange(0, 12 + (int)bytes);
                    inbox.Rects--;
                    if (inbox.Rects == 0) watch.Turns++;
                    continue;
                }

                inbox.Skip = bytes;
                held.RemoveRange(0, 12);
                inbox.Rects--;
                continue;
            }

            if (held.Count == 0) return;

            switch (held[0])
            {
                // 檔案傳輸：type、contentType、contentParam（2 個位元組，UltraVNC 照它自己的位元組順序直接放，Windows 是小的在前）、size、length，再來是 length 個位元組的內容；太長的只留頭、內容丟掉
                // 下載時機台回的檔頭（rfbFileHeader）在內容後面多 4 個位元組：檔案大小的高位（不算在 length 裡）
                case FileTransfer:
                    if (held.Count < 12) return;
                    var size = Number([.. held.GetRange(4, 4)]);
                    var length = Number([.. held.GetRange(8, 4)]);
                    var kept = length <= MaxKept;
                    var more = held[1] == FileHeader && kept ? 4 : 0;
                    if (kept && held.Count < 12 + length + more) return;
                    var high = more > 0 ? Number([.. held.GetRange(12 + (int)length, 4)]) : 0;
                    inbox.Ready.Enqueue(new Message(held[1], (ushort)(held[2] | (held[3] << 8)), size, length, kept ? [.. held.GetRange(12, (int)length)] : [], high));
                    held.RemoveRange(0, kept ? 12 + (int)length + more : 12);
                    inbox.Skip = kept ? 0 : length;
                    break;

                // 畫面更新：type、pad、幾塊
                case FramebufferUpdate:
                    if (held.Count < 4) return;
                    inbox.Rects = (held[2] << 8) | held[3];

                    held.RemoveRange(0, 4);
                    break;

                // 鈴聲、保持連線：只有一個位元組
                case Bell:
                case KeepAlive:
                    held.RemoveAt(0);
                    break;

                // 剪貼簿：type、pad、長度，再來是字（機台的系統字碼頁，換行只有 LF）；放得下的留著給 Run 看，太長的丟掉
                case CutText:
                    if (held.Count < 8) return;
                    var cut = Number([.. held.GetRange(4, 4)]);
                    var whole = cut <= MaxCut;
                    if (whole && held.Count < 8 + cut) return;
                    if (whole) inbox.Cuts.Enqueue(Encoding.Latin1.GetString([.. held.GetRange(8, (int)cut)]));
                    held.RemoveRange(0, whole ? 8 + (int)cut : 8);
                    inbox.Skip = whole ? 0 : cut;
                    break;

                // 畫面大小換了：type、pad、寬、高
                case ResizeFrameBuffer:
                    if (held.Count < 6) return;
                    held.RemoveRange(0, 6);
                    break;

                // 文字交談：type、pad、長度，再來是字；長度是開、關、結束的代碼時後面沒有字
                case TextChat:
                    if (held.Count < 8) return;
                    var chat = Number([.. held.GetRange(4, 4)]);
                    held.RemoveRange(0, 8);
                    inbox.Skip = chat >= 0xFFFFFFFD ? 0 : chat;
                    break;

                // 機台的狀態（例：遠端輸入開或關）：固定 12 個位元組
                case ServerState:
                    if (held.Count < 12) return;
                    held.RemoveRange(0, 12);
                    break;

                default:
                    throw new Fault("odd-message", null, $"{held[0]}");
            }
        }
    }

    /// <summary>等到一件事成立：收的那一條執行緒每收到一段就叫醒這裡看一次；給了上限而等過頭是 stalled，收的那一邊斷了是 closed（照這一步、這個對象）</summary>
    /// <param name="ready">成立了沒（在鎖著收進來的訊息時看）</param>
    /// <param name="limit">最多等多久；null 是不限</param>
    private static async Task Await(Inbox inbox, Func<bool> ready, TimeSpan? limit, CancellationToken token, string step, string? subject)
    {
        while (true)
        {
            lock (inbox)
            {
                if (ready()) return;

                token.ThrowIfCancellationRequested();

                if (inbox.Failed is { } failed)
                {
                    throw failed switch
                    {
                        Fault { Outcome: "odd-encoding" or "odd-message" } fault => fault,
                        { InnerException: SocketException socket } => new Fault("closed", step, subject, Said(socket)),
                        _ => new Fault("closed", step, subject),
                    };
                }
            }

            try
            {
                if (!await inbox.Arrived.WaitAsync(limit ?? Timeout.InfiniteTimeSpan, token)) throw new Fault("stalled", step, subject);
            }
            catch (OperationCanceledException)
            {
                throw new OperationCanceledException(token);
            }
        }
    }

    /// <summary>一則按鍵訊息：type、按下或放開、pad、鍵的代碼</summary>
    private static byte[] Key(uint key, bool down) =>
        [KeyEvent, (byte)(down ? 1 : 0), 0, 0, .. Big(key)];

    /// <summary>把 zlib 壓過的一塊解開</summary>
    private static byte[] Inflate(byte[] packed)
    {
        using var source = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress);
        using var plain = new MemoryStream();

        source.CopyTo(plain);

        return plain.ToArray();
    }

    /// <summary>組一則檔案傳輸訊息：type、contentType、contentParam（小的在前，跟 UltraVNC 一樣不換位元組順序）、size、length、資料</summary>
    private static byte[] Compose(byte contentType, ushort contentParam, uint size, byte[]? data)
    {
        var body = data ?? [];
        return [FileTransfer, contentType, (byte)contentParam, (byte)(contentParam >> 8), .. Big(size), .. Big((uint)body.Length), .. body];
    }

    /// <summary>Windows 回報的原文與錯誤代碼，例：「連線嘗試失敗…。 (10060)」</summary>
    private static string Said(SocketException error) =>
        $"{error.Message} ({error.ErrorCode})";

    /// <summary>機台拒絕連線：讀它附的原因原文（細節與收到的回覆都是它）</summary>
    private static async Task<Fault> Rejected(Session session, CancellationToken token)
    {
        var reason = await Reason(session, token);

        return new Fault("rejected", null, reason, reason);
    }

    /// <summary>VNC 驗證的回應：密碼截斷補零到 8 bytes，每個 byte 位元反轉當 DES 金鑰，加密 16 bytes 挑戰</summary>
    private static byte[] Respond(byte[] challenge, string password)
    {
        var key = Encoding.ASCII.GetBytes(password).Concat(new byte[8]).Take(8)
            .Select(one => (byte)Enumerable.Range(0, 8).Aggregate(0, (bits, at) => (bits << 1) | ((one >> at) & 1)))
            .ToArray();

#pragma warning disable SYSLIB0021
        using var des = DES.Create();
#pragma warning restore SYSLIB0021
        des.Mode = CipherMode.ECB;
        des.Padding = PaddingMode.None;
        des.Key = key;

        using var encryptor = des.CreateEncryptor();
        var response = new byte[16];
        encryptor.TransformBlock(challenge, 0, 16, response, 0);
        return response;
    }

    /// <summary>伺服器拒絕時附的原因原文；機台沒附完就關了連線，照實寫讀不到原因與那時的結束代碼（記進那一列的回覆）</summary>
    private static async Task<string?> Reason(Session session, CancellationToken token)
    {
        try
        {
            var length = Number(await Read(session, 4, token, "auth", null));
            return Encoding.UTF8.GetString(await Read(session, (int)Math.Min(length, 1024), token, "auth", null));
        }
        catch (IOException error)
        {
            return $"讀不到原因（{error.Message}）";
        }
    }

    /// <summary>讀滿 count 個位元組；對方關掉是 closed、等到這條連線的收送逾時是 stalled（都帶著在等哪一步），按了取消就照取消往上走</summary>
    /// <param name="step">在等哪一步</param>
    /// <param name="subject">那一步在等哪一個資料夾或檔案</param>
    private static async Task<byte[]> Read(Session session, int count, CancellationToken token, string step, string? subject)
    {
        var buffer = new byte[count];

        await Fill(session, buffer, count, token, step, subject);

        return buffer;
    }

    /// <summary>照長度讀掉不要的內容；對方關掉是 closed、等太久是 stalled</summary>
    private static async Task Skip(Session session, long count, CancellationToken token, string step, string? subject)
    {
        var buffer = new byte[65536];

        for (var left = count; left > 0;)
        {
            var take = (int)Math.Min(left, buffer.Length);
            await Fill(session, buffer, take, token, step, subject);
            left -= take;
        }
    }

    /// <summary>讀滿 count 個位元組：一次一次收到滿為止</summary>
    private static async Task Fill(Session session, byte[] buffer, int count, CancellationToken token, string step, string? subject)
    {
        for (var read = 0; read < count;)
        {
            var piece = new byte[count - read];
            var got = await Receive(session, piece, piece.Length, token, step, subject);
            Array.Copy(piece, 0, buffer, read, got);
            read += got;
        }
    }

    /// <summary>收一次（最多 count 個位元組）：在背景的執行緒上照連線的收送逾時等；對方關掉是 closed、逾時是 stalled、按了取消（連線被關掉）照取消往上走</summary>
    /// <returns>收到幾個位元組（至少一個）</returns>
    private static async Task<int> Receive(Session session, byte[] buffer, int count, CancellationToken token, string step, string? subject)
    {
        try
        {
            var got = await Task.Run(() => session.Stream.Read(buffer, 0, count));
            return got > 0 ? got : throw new Fault("closed", step, subject);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (IOException error) when (error is not Fault && error.InnerException is SocketException { SocketErrorCode: SocketError.TimedOut })
        {
            throw new Fault("stalled", step, subject);
        }
        catch (IOException error) when (error is not Fault && error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted } socket)
        {
            throw new Fault("closed", step, subject, Said(socket));
        }
    }

    /// <summary>送出一段並等它送完：在背景的執行緒上照連線的收送逾時等；逾時是 write-stalled，按了取消（連線被關掉）照取消往上走</summary>
    private static async Task Write(Session session, byte[] bytes, CancellationToken token)
    {
        try
        {
            await Task.Run(() =>
            {
                session.Stream.Write(bytes, 0, bytes.Length);
                session.Stream.Flush();
            });
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.TimedOut } socket)
        {
            throw new Fault("write-stalled", null, null, Said(socket));
        }
        catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted } socket)
        {
            // 機台那一端把連線關了（例：UltraVNC 收到一半當掉）：照「機台把連線關了」寫，收到的回覆是 Windows 的原文
            throw new Fault("closed", null, null, Said(socket));
        }
    }

    private static uint Number(byte[] bytes) => bytes.Aggregate(0u, (sum, one) => (sum << 8) | one);

    private static byte[] Big(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>機台送來、還沒湊成一則的位元組，與湊好了還沒看的訊息</summary>
    internal sealed class Inbox
    {
        /// <summary>收到了、還沒湊成一則的</summary>
        public List<byte> Held { get; } = [];

        /// <summary>接下來還要丟掉幾個位元組（畫面更新的像素、剪貼簿的字、太長的內容）</summary>
        public long Skip { get; set; }

        /// <summary>這一則畫面更新還有幾塊沒讀</summary>
        public int Rects { get; set; }

        /// <summary>每像素幾位元組：丟畫面更新的像素時要用</summary>
        public int BytesPerPixel { get; init; } = 4;

        /// <summary>湊好了的檔案傳輸訊息</summary>
        public Queue<Message> Ready { get; } = new();

        /// <summary>機台送來的剪貼簿的字，一次一則</summary>
        public Queue<string> Cuts { get; } = new();

        /// <summary>Run 正在看的那一塊畫面；沒在看是 null</summary>
        public Patch? Watch { get; set; }

        /// <summary>連線關了：收的那一條執行緒不必再等</summary>
        public bool Closed { get; set; }

        /// <summary>收到一段（或收的那一邊停了）就放一次</summary>
        public SemaphoreSlim Arrived { get; } = new(0);

        /// <summary>收的那一邊為什麼停了；還在收是 null</summary>
        public Exception? Failed { get; set; }
    }

    /// <summary>機台畫面上的一塊（Run 用它等「執行」視窗）：留著上一次收到的樣子，新的一塊到了就比出哪裡變了</summary>
    /// <param name="left">這一塊的左邊（像素）</param>
    /// <param name="top">這一塊的上邊</param>
    /// <param name="wide">寬</param>
    /// <param name="high">高</param>
    /// <param name="depth">每像素幾位元組</param>
    internal sealed class Patch(int left, int top, int wide, int high, int depth)
    {
        private readonly byte[] pixels = new byte[wide * high * depth];

        /// <summary>整塊收到過一次了：之後才比得出哪裡變了</summary>
        public bool Based { get; private set; }

        /// <summary>收完幾則落在這一塊裡的畫面更新</summary>
        public long Turns { get; set; }

        /// <summary>上一次清掉之後變了的範圍（這一塊裡的座標）；沒變是 null</summary>
        public (int Left, int Top, int Right, int Bottom)? Changed { get; private set; }

        /// <summary>忘掉變了的範圍：接下來只看從現在起變的</summary>
        public void Forget() => Changed = null;

        /// <summary>那一個矩形有一部分落在這一塊裡</summary>
        public bool Meets(int x, int y, int width, int height) =>
            x < left + wide && x + width > left && y < top + high && y + height > top;

        /// <summary>收下一個矩形的像素：跟留著的比，記下變了的範圍，再換成新的</summary>
        /// <param name="held">收到的位元組</param>
        /// <param name="at">像素從哪裡開始</param>
        public void Take(int x, int y, int width, int height, List<byte> held, int at, int bytes)
        {
            // 矩形落在這一塊裡的那幾欄、那幾列
            var fromX = Math.Max(x, left);
            var toX = Math.Min(x + width, left + wide);
            var fromY = Math.Max(y, top);
            var toY = Math.Min(y + height, top + high);
            var row = new byte[(toX - fromX) * bytes];

            for (var line = fromY; line < toY; line++)
            {
                held.CopyTo(at + ((line - y) * width + (fromX - x)) * bytes, row, 0, row.Length);
                var kept = pixels.AsSpan(((line - top) * wide + (fromX - left)) * depth, row.Length);

                if (Based && !kept.SequenceEqual(row))
                {
                    // 這一列哪幾個像素變了
                    var first = 0;
                    var last = toX - fromX - 1;

                    while (first < last && kept.Slice(first * bytes, bytes).SequenceEqual(row.AsSpan(first * bytes, bytes))) first++;
                    while (last > first && kept.Slice(last * bytes, bytes).SequenceEqual(row.AsSpan(last * bytes, bytes))) last--;

                    var now = (Left: fromX - left + first, Top: line - top, Right: fromX - left + last, Bottom: line - top);
                    Changed = Changed is { } was
                        ? (Math.Min(was.Left, now.Left), Math.Min(was.Top, now.Top), Math.Max(was.Right, now.Right), Math.Max(was.Bottom, now.Bottom))
                        : now;
                }

                row.CopyTo(kept);
            }

            Based |= fromX == left && toX == left + wide && fromY == top && toY == top + high;
        }
    }

    /// <summary>一則檔案傳輸訊息</summary>
    /// <param name="High">下載時機台回的檔頭才有：檔案大小的高位</param>
    internal sealed record Message(byte ContentType, ushort ContentParam, uint Size, uint Length, byte[] Data, uint High = 0);

    #endregion

    #region 對照

    /// <summary>連上之後每一步最多等多久（這條連線的收送逾時）；vncscp.vncscp_note 的「等了 10 秒」照這個值寫</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    /// <summary>機台報的檔案傳輸版本 4 以後，遠端路徑與檔名用 UTF-8（2026-10-15 對 UltraVNC 1.8.3 實測，ANSI 送的中文檔名在機台上變亂碼）；機台送來的中止原因也照它讀</summary>
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    /// <summary>這一台電腦的系統字碼頁（ANSI，例：繁體中文 Windows 是 950）：機台的檔案傳輸版本 4 以前，UltraVNC Viewer 照它送遠端路徑與檔名（CP_ACP）</summary>
    [DllImport("kernel32.dll")]
    private static extern uint GetACP();

    /// <summary>從這一版起遠端路徑與檔名用 UTF-8（UltraVNC 的 FT_PROTO_VERSION_4，1.7.1.9 起）</summary>
    private const int Utf8Version = 4;

    /// <summary>從這一版起有「檔案傳輸開著、關了」的訊息（UltraVNC 的 FT_PROTO_VERSION_3）</summary>
    private const int SessionVersion = 3;

    /// <summary>畫面只要 Raw 編碼</summary>
    private const uint RawEncoding = 0;

    /// <summary>要機台報檔案傳輸版本的假編碼（UltraVNC 的 rfbEncodingFTProtocolVersion）</summary>
    private const uint FTProtocolVersionEncoding = 0xFFFF8002;

    /// <summary>一塊送多少</summary>
    private const int Block = 8192;

    /// <summary>收到的訊息內容超過這麼長就讀掉不留</summary>
    private const uint MaxKept = 1 << 20;

    /// <summary>機台送來的剪貼簿的字超過這麼長就讀掉不留（Run 等的那幾句都很短）</summary>
    private const uint MaxCut = 1 << 16;

    /// <summary>湊好還沒看的檔案傳輸訊息最多留幾則，超過就先不收（下載時一則最多 32 KB 多一點）</summary>
    private const int Backlog = 256;

    /// <summary>下載中的檔在本機先叫什麼：要存成的名字後面接它，收完才換回來</summary>
    private const string PartSuffix = ".vncscp-part";

    /// <summary>等「執行」視窗時看機台螢幕左下角多大一塊（像素）：Windows 把「執行」視窗開在主螢幕工作區的左下角</summary>
    private const int RunWide = 960;
    private const int RunHigh = 600;

    /// <summary>那一塊裡的變化至少這麼大才算冒出一個視窗（「執行」視窗在 100% 縮放大約 400 × 200）</summary>
    private const int DialogWide = 200;
    private const int DialogHigh = 100;

    /// <summary>游標閃一下的變化：比這個窄、高度在這兩個數之間（100% 縮放是 1 × 15 左右，縮放 200% 也在裡面）</summary>
    private const int CaretWide = 6;
    private const int CaretLow = 8;
    private const int CaretHigh = 80;

    /// <summary>游標那一列的變化至少這麼寬才算貼上了一行字</summary>
    private const int PastedWide = 40;

    /// <summary>協定裡修改時間的寫法（UTC，只到分鐘）</summary>
    private const string Stamp = "MM/dd/yyyy HH:mm";

    private const byte VncAuthentication = 2;
    private const byte FramebufferUpdate = 0;
    private const byte Bell = 2;
    private const byte CutText = 3;
    private const byte ResizeFrameBuffer = 4;
    private const byte TextChat = 11;
    private const byte KeepAlive = 13;
    private const byte ServerState = 0xAD;

    /// <summary>用戶端送的：要一塊畫面、按鍵、剪貼簿的字</summary>
    private const byte UpdateRequest = 3;
    private const byte KeyEvent = 4;
    private const byte ClientCutText = 6;

    /// <summary>按鍵的代碼（X11 keysym）：Windows 鍵、Ctrl、Enter；字母就是它的小寫字元</summary>
    private const uint KeyWin = 0xFFEB;
    private const uint KeyControl = 0xFFE3;
    private const uint KeyEnter = 0xFF0D;
    private const uint KeyEscape = 0xFF1B;
    private const byte FileTransfer = 7;
    private const byte FileTransferRequest = 3;
    private const byte FileHeader = 4;
    private const byte FileTransferAccess = 14;
    private const byte FileTransferSessionStart = 15;
    private const byte FileTransferSessionEnd = 16;
    private const byte FileTransferProtocolVersion = 17;

    /// <summary>檔案傳輸的版本：要權限時帶給機台（UltraVNC 的 rfbFileTransferVersion）</summary>
    private const byte FileTransferVersion = 3;
    private const byte FilePacket = 5;
    private const byte EndOfFile = 6;
    private const byte AbortFileTransfer = 7;
    private const byte FileTransferOffer = 8;
    private const byte FileAcceptHeader = 9;
    private const byte Command = 10;
    private const byte CommandReturn = 11;
    private const byte DirCreate = 1;
    private const byte FileDelete = 4;
    private const byte DirContentRequest = 1;
    private const byte DirPacket = 2;

    /// <summary>要的是磁碟清單（rfbRDrivesList）</summary>
    private const ushort DrivesList = 2;

    /// <summary>要的是一個資料夾的內容（rfbRDirContent）</summary>
    private const ushort DirContent = 1;

    /// <summary>要資料夾內容時加上：每一項給 WIN32_FIND_DATAW（rfbRDirContentUnicode）</summary>
    private const ushort DirContentUnicode = 0x8000;

    /// <summary>機台回的那一項是 WIN32_FIND_DATAW（rfbADirUnicode）</summary>
    private const ushort DirUnicode = 0x8000;

    /// <summary>資料夾在但讀不到（rfbADirInaccessible，新版 UltraVNC）</summary>
    private const ushort DirInaccessible = 18;
    private const uint CannotCreate = 0xFFFFFFFF;

    /// <summary>下載時送進請求的 size：0 是內容不壓縮</summary>
    private const uint Uncompressed = 0;

    /// <summary>下載時機台回的那一塊是 zlib 壓過的（FilePacket 的 size）</summary>
    private const uint Zipped = 1;

    #endregion
}
