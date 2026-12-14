using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using HelixStudio.Contract;
using HelixStudio.Core;
using HelixStudio.Logic;
using HelixStudio.Service;
using Microsoft.Win32;

namespace HelixStudio.Views;

/// <summary>日誌這一頁（控制器）：左邊一筆一列（共用表格，工具列有搜尋、日期範圍、N 筆與匯出），右邊選中那一筆；使用者的一個動作一支，交給 LogService，拿回來的 Model 整份綁上</summary>
public partial class LogPanel : UserControl
{
    private readonly LogService service = new();

    /// <summary>表格的版面存在設定裡</summary>
    private readonly SettingsService settings = new();

    /// <summary>現在綁著的那一份；還沒顯示過是空的一份</summary>
    private LogLogic.LogView Model => DataContext as LogLogic.LogView ?? new LogLogic.LogView();

    /// <summary>備好這一頁</summary>
    public LogPanel()
    {
        InitializeComponent();

        // 表格交回來的版面看不懂：版面回到預設，原文記進日誌
        Records.Failed += (_, error) => Journal.Kept(() => new LogService().LoadFailed(error, null));
    }

    #region 日誌

    /// <summary>日誌顯示出來：照現在的搜尋字與日期，從 vw_event_log 重讀一次（涵蓋到封存的月份一起讀）；「多久前」在這一刻算</summary>
    private void Shown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
        {
            return;
        }

        DataContext = service.LoadLog(Model.query, Model.from_text, Model.to_text, Model.picked, false, settings.LoadLayout(TableKey), Model.exported);
    }

    /// <summary>從頂端出錯那一條按「看日誌」：搜尋與日期清空、選到那一筆；已經在日誌這一頁就當場重讀，不在就等顯示出來時照它讀</summary>
    /// <param name="rowKey">那一筆的 row_key（event_log:流水號）</param>
    public void Pick(string rowKey)
    {
        DataContext = new[] { IsVisible }
            .Where(one => one)
            .Select(_ => (object)service.LoadLog(string.Empty, string.Empty, string.Empty, rowKey, false, Model.layout, null))
            .DefaultIfEmpty(new LogLogic.LogView { picked = rowKey, layout = Model.layout })
            .First();
    }

    /// <summary>工具要看自己的日誌：搜尋框帶上那個字、日期清空；已經在日誌這一頁就當場重讀，不在就等顯示出來時照它讀</summary>
    /// <param name="query">搜尋框要帶的字（例：那支工具的名稱）；空字串是看全部</param>
    public void Find(string query)
    {
        DataContext = new[] { IsVisible }
            .Where(one => one)
            .Select(_ => (object)service.LoadLog(query, string.Empty, string.Empty, string.Empty, false, Model.layout, null))
            .DefaultIfEmpty(new LogLogic.LogView { query = query, layout = Model.layout })
            .First();
    }

    /// <summary>在表格的工具列打字搜尋、改日期（打字或從選日期挑）、封存資料夾讀不到那一條按重試：搜尋與兩格日期現在的字一起查；上一次匯出的那一句收掉</summary>
    private void Filter(object? sender, Table.Act e)
    {
        DataContext = service.LoadLog(e.Text, e.From, e.To, Model.picked, false, Model.layout, null);
    }

    /// <summary>調了表格的版面（拖表頭換順序、拉寬、藏欄、凍結、按表頭排序）：存起來，照新的版面重讀（照哪一欄排由資料庫排好）</summary>
    private void Arrange(object? sender, Table.Act e)
    {
        settings.LoadArranged(TableKey, e.Text);

        DataContext = service.LoadLog(Model.query, Model.from_text, Model.to_text, Model.picked, false, settings.LoadLayout(TableKey), Model.exported);
    }

    /// <summary>點表格的一列、上下鍵換一列：右邊換成那一筆</summary>
    private void Pick(object? sender, Table.Act e) =>
        new[] { e.Item }.OfType<LogLogic.RowItem>().Where(one => one.row_key != Model.picked).ToList().ForEach(one =>
        {
            DataContext = service.LoadLog(Model.query, Model.from_text, Model.to_text, one.row_key, false, Model.layout, Model.exported);
        });

    /// <summary>複製選中那一筆的全部資訊（一行一欄「欄名：值」）：真的放進剪貼簿才寫已複製，直到選了別一筆；剪貼簿被別的程式佔著就維持「複製」</summary>
    private void Copy(object sender, RoutedEventArgs e) =>
        new[] { Model.pick }.OfType<LogLogic.PickView>().ToList().ForEach(one =>
        {
            // 第一步：放進剪貼簿
            var copied = true;

            try
            {
                Clipboard.SetDataObject(one.copy_text, true);
            }
            catch (ExternalException error)
            {
                // 剪貼簿被別的程式佔著：按鈕維持「複製」，原文記進日誌
                copied = false;
                Journal.Kept(() => new LogService().LoadFailed(error, null));
            }

            // 第二步：照結果重讀
            DataContext = service.LoadLog(Model.query, Model.from_text, Model.to_text, Model.picked, copied, Model.layout, Model.exported);
        });

    /// <summary>表格「工具 › 匯出」：Windows 的另存新檔（檔名先帶好），畫面上列著什麼就寫成一張表（CSV）；欄照表格現在顯示的欄與順序，再接右邊那一筆的帳號、方法、輸入、呼叫堆疊（表格上已經有的不重複）；寫完工具列底下寫「已匯出 N 筆：檔名」，表格只列匯出的那幾筆，記進日誌</summary>
    private void Export(object? sender, Table.Act e)
    {
        // 第一步：另存新檔
        var box = new SaveFileDialog
        {
            Title = "匯出日誌",
            FileName = Model.export_name,
            DefaultExt = ".csv",
            Filter = "CSV（逗號分隔）（*.csv）|*.csv",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };

        var chosen = new[] { (Window.GetWindow(this) is { } owner ? box.ShowDialog(owner) : box.ShowDialog()) == true }.Where(one => one).Select(_ => box.FileName).ToList();

        // 第二步：選了位置就照表格現在的欄寫檔，記進日誌
        chosen.ForEach(path =>
        {
            var view = Model;
            var shown = Records.ShownColumns();
            var columns = shown
                .Concat(((TableColumn[])Resources["Detail"]).Where(one => shown.All(column => column.Key != one.Key)))
                .Select(one => new LogLogic.ExportColumn { key = one.Key, header = one.Header })
                .ToList();
            var act = App.Actions.Start("匯出日誌", "LogLogic.Export", ("範圍", view.range_text), ("搜尋", view.query.Trim()), ("檔案", path));

            try
            {
                var answer = service.LoadExported(view, columns, path);

                new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());

                // 寫不進去：錯誤原文連整條呼叫堆疊一起記
                answer.faults.Take(1).ToList().ForEach(act.Fail);
                new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));

                // 第三步：結果寫在工具列底下；表格只列匯出的那幾筆（「N 筆」對得上）
                DataContext = service.LoadLog(view.query, view.from_text, view.to_text, view.picked, false, view.layout, answer);
            }
            catch (Exception error)
            {
                act.Fail(error);
                throw;
            }
        });
    }

    #endregion

    #region 對照

    /// <summary>這一張表在設定裡的代碼</summary>
    private const string TableKey = "log";

    #endregion
}
