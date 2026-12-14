using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using HelixStudio.Contract;
using InSpecTool.Logic;
using InSpecTool.Service;
using Microsoft.Win32;

namespace InSpecTool;

/// <summary>歸檔視窗：InSpec 寫入了一筆結果（操作員自己用 InSpec 跑，或開跑後 InSpec 不見、平台被關掉），只填料號，確認路徑再歸檔；一次一筆，有下一筆就換下一筆</summary>
/// <remarks>畫面上的控制器：使用者的一個動作一支，交給 InspecService，拿回來的 Model 整份綁上（DataContext 只在顯示等著歸檔的那一筆時與每一個動作的最後設）。
/// 等著歸檔的是哪幾筆、路徑怎麼算、料號從選的檔帶出什麼、改存到備份怎麼寫都在 vw_inspec；畫面上每一格都在 XAML 綁著 Model，這裡不改任何一格。Esc 不關，關掉要按不歸檔。</remarks>
public partial class Manual : Window
{
    /// <summary>量測頁的串接</summary>
    private readonly InspecService service;

    /// <summary>平台的日誌：歸檔、不歸檔記進去</summary>
    private readonly IActionLog actions;

    /// <summary>歸檔了一筆或不歸檔：量測頁的最近執行跟著換</summary>
    public event RoutedEventHandler? Archived;

    /// <summary>現在綁著的那一份</summary>
    private InspecLogic.ManualModel Model => (InspecLogic.ManualModel)DataContext;

    /// <summary>備好這個視窗</summary>
    /// <param name="service">量測頁的串接</param>
    /// <param name="actions">平台的日誌</param>
    public Manual(InspecService service, IActionLog actions)
    {
        InitializeComponent();

        this.service = service;
        this.actions = actions;
    }

    /// <summary>打開、InSpec 又寫入了：擺上等著歸檔的第一筆；換了一筆就換上它的路徑與料號，游標在料號；同一筆只換標題下那一行（待歸檔幾筆）；最後一筆改存到備份、只剩關閉時不換</summary>
    public void Shown()
    {
        if (DataContext is InspecLogic.ManualModel { finished: true }) return;

        var before = (DataContext as InspecLogic.ManualModel)?.item?.id;

        DataContext = service.LoadPending(DataContext as InspecLogic.ManualModel);

        if (Model.item?.id == before) return;

        Part.Focus();
        Part.SelectAll();
    }

    /// <summary>打了料號：原因拿掉；路徑還是自動帶的就跟著換（只看，不記下來）</summary>
    /// <param name="sender">料號框</param>
    /// <param name="e">打的字寫進 Model</param>
    private void PartTyped(object sender, DataTransferEventArgs e)
    {
        DataContext = service.LoadPart(Model);
    }

    /// <summary>自己改了路徑：之後改料號不再動它，原因拿掉；按下歸檔才記下來</summary>
    /// <param name="sender">路徑框</param>
    /// <param name="e">打的字寫進 Model</param>
    private void WhereTyped(object sender, DataTransferEventArgs e)
    {
        DataContext = service.LoadWhere(Model);
    }

    /// <summary>選擇檔案：Windows 的另存新檔，從目前路徑的資料夾開始；路徑就是選的檔，料號從檔名 {料號}_{批號}.txt 帶出來（按下歸檔才記下來）</summary>
    /// <param name="sender">選擇檔案…</param>
    /// <param name="e">這一次點擊</param>
    private void Browse(object sender, RoutedEventArgs e)
    {
        var now = Model.target.Trim();
        var pick = new SaveFileDialog
        {
            Title = (string)FindResource("BrowseTitle"),
            Filter = (string)FindResource("BrowseFilter"),
            OverwritePrompt = false,
            FileName = Path.GetFileName(now),
            InitialDirectory = Path.GetDirectoryName(now) ?? string.Empty,
        };

        if (pick.ShowDialog(this) != true) return;

        DataContext = service.LoadPicked(Model, pick.FileName);
    }

    /// <summary>歸檔到路徑：這時才記下選的檔、打的路徑與確認的料號；寫不成原因寫在路徑下面；寫成了換下一筆（改存到備份的寫在按鈕左邊），沒有下一筆就關掉，最後一筆改存到備份就留著、只剩關閉</summary>
    /// <param name="sender">歸檔到路徑</param>
    /// <param name="e">這一次點擊</param>
    private void Export(object sender, RoutedEventArgs e)
    {
        if (Model.item is null || Model.finished) return;

        var act = actions.Start("歸檔到路徑", "InspecLogic.Export", ("路徑", Model.target.Trim()), ("料號", Model.part.Trim()));
        var before = Model.item.id;

        try
        {
            DataContext = service.LoadExported(Model);

            // 照結果記做完：寫成了換下一筆或留著；寫不成記原因
            new[] { Model }.Where(one => one.answer?.kind == "error").ToList().ForEach(one => act.Fail(one.answer!.message));
            new[] { Model }.Where(one => one.answer?.kind != "error").ToList().ForEach(_ => act.Done());
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }

        if (Model.answer?.kind == "error") return;

        Archived?.Invoke(this, e);

        if (Model.item is null)
        {
            Close();
            return;
        }

        if (Model.finished || Model.item.id == before) return;

        Part.Focus();
        Part.SelectAll();
    }

    /// <summary>不歸檔：這一筆留在最近執行裡、沒有歸檔；有下一筆就換下一筆，沒有就關掉視窗</summary>
    /// <param name="sender">不歸檔</param>
    /// <param name="e">這一次點擊</param>
    private void Skip(object sender, RoutedEventArgs e)
    {
        var act = actions.Start("不歸檔", "InspecLogic.Skip", ("程式", Model.item?.program_name ?? string.Empty), ("寫入", Model.item?.written_text ?? string.Empty));

        try
        {
            DataContext = service.LoadSkipped(Model);
            act.Done();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }

        Archived?.Invoke(this, e);

        if (Model.item is null)
        {
            Close();
            return;
        }

        Part.Focus();
        Part.SelectAll();
    }

    /// <summary>複製內容：按鈕換成已複製</summary>
    /// <param name="sender">複製</param>
    /// <param name="e">這一次點擊</param>
    private void Copy(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(Model.item?.export ?? string.Empty);
        DataContext = service.LoadCopied(Model);
    }

    /// <summary>關閉：最後一筆改存到備份之後，看完了關掉；底下就是量測頁</summary>
    /// <param name="sender">關閉</param>
    /// <param name="e">這一次點擊</param>
    private void Shut(object sender, RoutedEventArgs e)
    {
        Close();
    }

    /// <summary>拖著標題那一塊移動視窗</summary>
    /// <param name="sender">外框</param>
    /// <param name="e">按下滑鼠</param>
    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is TextBox or Button) return;

        DragMove();
    }

    /// <summary>在路徑或料號框按 Enter 歸檔（焦點在別的按鈕上時 Enter 照那顆按鈕）；Esc 不關，關掉要按不歸檔</summary>
    /// <param name="sender">這個視窗</param>
    /// <param name="e">按下的鍵</param>
    private void Keys(object sender, KeyEventArgs e)
    {
        e.Handled = e.Key == Key.Escape;

        if (e.Key == Key.Enter && e.OriginalSource is TextBox { IsReadOnly: false })
        {
            e.Handled = true;
            Export(sender, e);
        }
    }
}
