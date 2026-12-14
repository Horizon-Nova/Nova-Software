using System.Runtime.InteropServices;

namespace HelixStudio.Contract;

/// <summary>Windows 的「選擇資料夾」視窗（IFileOpenDialog 選資料夾模式）：.NET 6 的 WPF 沒有內建，Win7 起都有這一個</summary>
/// <remarks>平台與每一支工具共用這一份：工具不必為了選資料夾另外帶 Windows Forms（平台的發佈裡沒有它，工具帶了會載不起來）。</remarks>
public static class Folder
{
    /// <summary>在檔案總管打開一個資料夾；還沒有就先建好（例：還沒封存過任何一個月的封存資料夾）</summary>
    /// <param name="path">那一個資料夾</param>
    public static void Show(string path)
    {
        System.IO.Directory.CreateDirectory(path);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    /// <summary>開「選擇資料夾」視窗；選了回那個資料夾的完整路徑，取消回空字串</summary>
    /// <param name="owner">蓋在哪一個視窗上面</param>
    /// <param name="start">一打開停在哪一個資料夾；不存在就照 Windows 的預設</param>
    /// <param name="title">視窗標題；空字串照 Windows 的預設</param>
    public static string Pick(IntPtr owner, string start, string title = "")
    {
        var dialog = (IFileOpenDialog)new FileOpenDialog();

        // 標題：有給才換
        new[] { title }.Where(one => one.Length > 0).ToList().ForEach(one => dialog.SetTitle(one));

        // 只挑資料夾、只要檔案系統上的
        dialog.GetOptions(out var options);
        dialog.SetOptions(options | PickFolders | ForceFileSystem);

        // 停在現在那一個資料夾
        new[] { start }
            .Where(one => one.Length > 0 && SHCreateItemFromParsingName(one, IntPtr.Zero, typeof(IShellItem).GUID, out _) == 0)
            .ToList()
            .ForEach(one =>
            {
                SHCreateItemFromParsingName(one, IntPtr.Zero, typeof(IShellItem).GUID, out var item);
                dialog.SetFolder(item);
            });

        // 按了確定才有結果
        return new[] { dialog.Show(owner) }
            .Where(one => one == 0)
            .Select(_ =>
            {
                dialog.GetResult(out var item);
                item.GetDisplayName(FileSystemPath, out var path);

                return path;
            })
            .DefaultIfEmpty(string.Empty)
            .First();
    }

    #region 對照

    /// <summary>FOS_PICKFOLDERS</summary>
    private const uint PickFolders = 0x00000020;

    /// <summary>FOS_FORCEFILESYSTEM</summary>
    private const uint ForceFileSystem = 0x00000040;

    /// <summary>SIGDN_FILESYSPATH</summary>
    private const uint FileSystemPath = 0x80058000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem item);

    /// <summary>檔案對話框的 COM 類別</summary>
    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FileOpenDialog
    {
    }

    /// <summary>開檔對話框：照 shobjidl.h 的順序宣告，用不到的方法留成佔位只為對齊 vtable</summary>
    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes();
        void SetFileTypeIndex();
        void GetFileTypeIndex();
        void Advise();
        void Unadvise();
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder();
        void GetCurrentSelection();
        void SetFileName();
        void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel();
        void SetFileNameLabel();
        void GetResult(out IShellItem item);
    }

    /// <summary>殼層裡的一個項目：這裡只用它拿完整路徑</summary>
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetAttributes();
        void Compare();
    }

    #endregion
}
