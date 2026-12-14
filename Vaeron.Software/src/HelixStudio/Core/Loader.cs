using System.IO;
using System.Runtime.Loader;
using HelixStudio.Contract;

namespace HelixStudio.Core;

/// <summary>把工具的組件載進來、建立它宣告的畫面，交給它保險箱、資料庫連線、日誌與封存，看它的設定時交給它搜尋字：資料庫碰不到的那一步</summary>
/// <remarks>同一個檔已經載過就用那一份：同名組件載兩份，WPF 找畫面資源會找錯份。載入的環境不能是可回收的：可回收的環境沒有人拿著就會被回收，之後找不到已經載過的那一份，會再載一份。</remarks>
public static class Loader
{
    /// <summary>載一支組件、建立裡面某一個型別：組件檔不在、型別找不到就是 null（原因由呼叫的那一端照 <see cref="Exists"/> 說）</summary>
    /// <param name="toolNo">工具代碼：保險箱的那一格掛在它底下</param>
    /// <param name="entry">組件檔的完整路徑</param>
    /// <param name="type">要建立的型別全名</param>
    /// <param name="connection">平台資料庫的連線，交給要用資料庫的工具</param>
    public static object? Create(string toolNo, string entry, string type, string connection)
    {
        // 載進來，找出它宣告的那個型別
        var found = new[] { entry }
            .Where(File.Exists)
            .Select(one => AssemblyLoadContext.All
                .SelectMany(context => context.Assemblies)
                .Where(loaded => !loaded.IsDynamic)
                .FirstOrDefault(loaded => string.Equals(loaded.Location, one, StringComparison.OrdinalIgnoreCase))
                ?? new AssemblyLoadContext(toolNo, false).LoadFromAssemblyPath(one))
            .Select(one => one.GetType(type))
            .OfType<Type>()
            .ToList();

        // 建立它，交給它保險箱（掛在它自己的代碼底下）、資料庫連線、日誌（記的每一筆掛在它的代碼底下）與封存
        var made = found.Select(one => Activator.CreateInstance(one)!).ToList();

        made.OfType<ITool>().ToList().ForEach(one => one.Secrets = new Vault { Prefix = $"tool:{toolNo}:" });
        made.OfType<IData>().ToList().ForEach(one => one.Connection = connection);
        made.OfType<IActions>().ToList().ForEach(one => one.Actions = new Journal { ToolNo = toolNo });
        made.OfType<IArchive>().ToList().ForEach(one => one.Archive = new ArchiveReader());

        return made.FirstOrDefault();
    }

    /// <summary>把平台設定這一次的搜尋字交給工具的設定畫面，回它搜到幾項；畫面沒有跟著篩（沒實作 <see cref="ISearch"/>）或沒有畫面是 null</summary>
    /// <param name="screen">工具的設定畫面；沒有是 null</param>
    /// <param name="word">這一次的搜尋字；空字串是不篩</param>
    public static int? Find(object? screen, string word) =>
        new[] { screen }
            .OfType<ISearch>()
            .Select(one =>
            {
                one.Search = word;

                return (int?)one.Found;
            })
            .FirstOrDefault();

    /// <summary>組件檔在不在</summary>
    /// <param name="entry">組件檔的完整路徑</param>
    public static bool Exists(string entry) =>
        File.Exists(entry);
}
