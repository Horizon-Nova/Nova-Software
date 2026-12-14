using HelixStudio.Contract;
using HelixStudio.Service;

namespace HelixStudio.Core;

/// <summary>平台的封存交給工具（與平台自己的日誌）的那一份：讀出日期範圍涵蓋到的已封存紀錄</summary>
/// <remarks>每一次讀都現查封存資料夾與 vw_archive，交給 ArchiveService；讀不開的封存檔（剛好被刪掉、壞掉）各記一筆錯誤進日誌，原文與整條呼叫堆疊都在。</remarks>
public class ArchiveReader : IArchiveReader
{
    /// <summary>讀一個主題在日期範圍裡已封存的那幾個月</summary>
    /// <param name="table">主題的名稱</param>
    /// <param name="from">開始日期；不限是 null</param>
    /// <param name="to">結束日期（含那一天）；不限是 null</param>
    public ArchiveRead Read(string table, DateOnly? from, DateOnly? to)
    {
        // 讀出涵蓋到的每一個檔
        var view = new ArchiveService().LoadRead(table, from, to);

        // 讀不開的檔：各記一筆錯誤
        view.faults.ForEach(one => Journal.Kept(() => new LogService().LoadFailed(one, null)));

        return view.read;
    }
}
