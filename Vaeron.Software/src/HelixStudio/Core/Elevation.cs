using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace HelixStudio.Core;

/// <summary>平台這一份行程與 Windows 之間：有沒有系統管理員權限、工作排程器的提權工作、只開一份、把已經開著的那一份叫到前面</summary>
/// <remarks>工作排程器的 COM 介面宣告在 <see cref="Native"/>；每一支照它回的 HRESULT 判斷，做不到時不丟例外。</remarks>
public static class Elevation
{
    #region 系統管理員

    /// <summary>這一份平台現在有沒有系統管理員權限</summary>
    public static bool Administrator() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>提權的工作有沒有登記在工作排程器裡（操作員同意過一次就會有）</summary>
    public static bool Scheduled() =>
        RootFolder() is { } folder && folder.GetTask(TaskName, out var task) == 0 && task is not null;

    /// <summary>叫工作排程器以系統管理員把平台叫起來：帶這一份的 PID 當 $(Arg0)（系統管理員那一份等這一份關掉才接手同一把鎖）；叫得動回 true</summary>
    /// <param name="afterPid">這一份的 PID</param>
    public static bool Run(int afterPid) =>
        RootFolder() is { } folder
            && folder.GetTask(TaskName, out var task) == 0 && task is not null
            && task.Run($"{afterPid}", out _) == 0;

    /// <summary>記住操作員這一次的同意：在工作排程器登記一個「以最高權限、在目前登入的使用者桌面上執行安裝資料夾裡的 HelixStudio.exe」的工作</summary>
    /// <remarks>這一刻已經是系統管理員那一份，登記得了。工作以最高權限執行，所以它指到的 exe 必須在一般權限改不到的地方（Program Files）；不是（開發、可攜）就不登記，之後仍走 UAC。</remarks>
    public static void Register()
    {
        // 這一份 exe 在哪裡：一般權限改不到的 Program Files 才登記
        var exe = Environment.ProcessPath ?? string.Empty;
        var safe = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
            .Where(one => one.Length > 0)
            .Any(root => exe.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

        // 這個使用者的桌面；一般權限那一份開起來會改叫工作排程器執行它
        var user = WindowsIdentity.GetCurrent().Name;

        // 工作的定義：以最高權限、在目前登入的使用者桌面上執行這一支 exe，$(Arg0) 帶舊那一份的 PID；按需求執行、不受電池與執行時間限制、同一時間只一份
        var xml =
            $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>{SecurityElement.Escape(user)}</Author>
                <Description>HelixStudio 以系統管理員在目前登入的使用者桌面上啟動</Description>
              </RegistrationInfo>
              <Principals>
                <Principal id="Author">
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>false</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(exe)}</Command>
                  <Arguments>--after $(Arg0)</Arguments>
                  <WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(exe) ?? string.Empty)}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;

        new[] { exe }
            .Where(_ => safe)
            .Select(_ => RootFolder())
            .OfType<Native.ITaskFolder>()
            .ToList()
            .ForEach(folder => folder.RegisterTask(TaskName, xml, CreateOrUpdate, user, null, InteractiveToken, null, out _));
    }

    #endregion

    #region 只開一份

    /// <summary>把已經開著的那一份平台叫回前面（縮小的還原）；回傳叫到了幾份</summary>
    public static int Bring()
    {
        var shown = Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName)
            .Where(one => one.Id != Environment.ProcessId && one.MainWindowHandle != IntPtr.Zero)
            .ToList();

        shown.ForEach(one =>
        {
            ShowWindow(one.MainWindowHandle, Restore);
            SetForegroundWindow(one.MainWindowHandle);
        });

        return shown.Count;
    }

    /// <summary>換一個權限重開時：等舊的那一份關掉（最多 15 秒），再等它放開「只開一個」的那把鎖（最多 5 秒）；拿到鎖回 true</summary>
    /// <param name="only">只開一份的那把鎖</param>
    /// <param name="after">舊的那一份的 PID</param>
    public static bool Take(Mutex only, int after)
    {
        Process.GetProcesses().Where(one => one.Id == after).ToList().ForEach(one => one.WaitForExit(15000));

        return WaitForSingleObject(only.SafeWaitHandle, 5000) is Signaled or Abandoned;
    }

    #endregion

    #region 對照

    /// <summary>開機就以系統管理員啟動：登記在工作排程器的工作叫什麼名字（移除平台時安裝檔照這個名字刪掉，三處要一致）</summary>
    public const string TaskName = "HelixStudio 以系統管理員啟動";

    /// <summary>登記工作：有就換、沒有就建（TASK_CREATE_OR_UPDATE）</summary>
    private const int CreateOrUpdate = 6;

    /// <summary>登記工作：在目前登入的使用者桌面上、用他的身分執行（TASK_LOGON_INTERACTIVE_TOKEN）</summary>
    private const int InteractiveToken = 3;

    /// <summary>ShowWindow 的還原：最小化的叫回原本大小</summary>
    private const int Restore = 9;

    /// <summary>等到那把鎖：舊的那一份放開了</summary>
    private const uint Signaled = 0x00000000;

    /// <summary>等到那把鎖：舊的那一份沒放開就結束，鎖一樣交到這一份手上</summary>
    private const uint Abandoned = 0x00000080;

    /// <summary>連上本機工作排程器，拿根資料夾；連不上回 null</summary>
    private static Native.ITaskFolder? RootFolder()
    {
        var service = (Native.ITaskService)Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;

        return service.Connect(null, null, null, null) == 0 && service.GetFolder("\\", out var folder) == 0 ? folder : null;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    #endregion
}
