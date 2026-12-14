using System.Runtime.InteropServices;

namespace HelixStudio.Core;

/// <summary>Windows 的 API 宣告：登記、查詢、執行工作排程器的工作用</summary>
/// <remarks>
/// 只有 COM 介面宣告；怎麼連、怎麼登記、怎麼執行寫在 Elevation。
/// 介面照 Windows SDK 的 taskschd.h 的順序宣告（沒用到的方法留成佔位，只為對齊 vtable 的位置），
/// 每一支都回 HRESULT（PreserveSig），做不到時照它回的碼判斷，不丟例外。
/// </remarks>
internal static class Native
{
    /// <summary>連上工作排程器（本機）</summary>
    [ComImport, Guid("2FABA4C7-4DA9-4013-9697-20CC3FD40F85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface ITaskService
    {
        [PreserveSig] int GetFolder([MarshalAs(UnmanagedType.BStr)] string path, out ITaskFolder folder);
        [PreserveSig] int GetRunningTasks();
        [PreserveSig] int NewTask();
        [PreserveSig] int Connect([MarshalAs(UnmanagedType.Struct)] object? server, [MarshalAs(UnmanagedType.Struct)] object? user, [MarshalAs(UnmanagedType.Struct)] object? domain, [MarshalAs(UnmanagedType.Struct)] object? password);
    }

    /// <summary>工作排程器的一個資料夾：這裡用根資料夾登記、查詢工作</summary>
    [ComImport, Guid("8CFAC062-A080-4C15-9A88-AA7C2AF80DFC"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface ITaskFolder
    {
        [PreserveSig] int GetName();
        [PreserveSig] int GetPath();
        [PreserveSig] int GetFolder();
        [PreserveSig] int GetFolders();
        [PreserveSig] int CreateFolder();
        [PreserveSig] int DeleteFolder();
        [PreserveSig] int GetTask([MarshalAs(UnmanagedType.BStr)] string path, out IRegisteredTask task);
        [PreserveSig] int GetTasks();
        [PreserveSig] int DeleteTask();
        [PreserveSig] int RegisterTask(
            [MarshalAs(UnmanagedType.BStr)] string path,
            [MarshalAs(UnmanagedType.BStr)] string xml,
            int flags,
            [MarshalAs(UnmanagedType.Struct)] object? userId,
            [MarshalAs(UnmanagedType.Struct)] object? password,
            int logonType,
            [MarshalAs(UnmanagedType.Struct)] object? sddl,
            [MarshalAs(UnmanagedType.Interface)] out object? task);
    }

    /// <summary>已經登記的一個工作：這裡用它按需求執行（帶這一份的 PID 當 $(Arg0)）</summary>
    [ComImport, Guid("9C86F320-DEE3-4DD1-B972-A303F26B061E"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IRegisteredTask
    {
        [PreserveSig] int GetName();
        [PreserveSig] int GetPath();
        [PreserveSig] int GetState();
        [PreserveSig] int GetEnabled();
        [PreserveSig] int PutEnabled();
        [PreserveSig] int Run([MarshalAs(UnmanagedType.Struct)] object? parameters, [MarshalAs(UnmanagedType.Interface)] out object? running);
    }
}
