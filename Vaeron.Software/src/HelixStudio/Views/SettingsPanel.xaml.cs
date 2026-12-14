using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using HelixStudio.Core;
using HelixStudio.Logic;
using HelixStudio.Service;

namespace HelixStudio.Views;

/// <summary>設定這一層（控制器）：左邊分類與節，右邊每一項；看工具時掛那支工具自己的設定畫面。使用者的一個動作一支，交給 SettingsService，拿回來的 Model 整份綁上</summary>
/// <remarks>
/// 工具的設定解鎖著時寫「已解鎖，M:SS 後自動鎖定」，每秒倒數一次（畫布指定的倒數）；還剩幾秒由 vw_setting 照這一刻算，倒數到 0 照 vw_setting 重讀，就是鎖定的樣子。
/// 換封存資料夾時先把已封存的檔搬過去，搬好才改設定。
/// </remarks>
public partial class SettingsPanel : UserControl
{
    private readonly SettingsService service = new();

    /// <summary>換封存資料夾時搬封存檔、開啟封存資料夾</summary>
    private readonly ArchiveService archive = new();

    /// <summary>解鎖著時的倒數：一秒一次</summary>
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>這一次讀到的解鎖到幾點（照 vw_setting 還剩幾秒，從讀到的那一刻算）</summary>
    private DateTime until = DateTime.MinValue;

    /// <summary>現在綁著的那一份；還沒打開過是空的一份</summary>
    private SettingsLogic.SettingsView Model => DataContext as SettingsLogic.SettingsView ?? new SettingsLogic.SettingsView();

    /// <summary>有人要關掉設定</summary>
    public event EventHandler? Closed;

    /// <summary>改了一項設定：主視窗照新的值重新套用</summary>
    public event EventHandler? Changed;

    /// <summary>備好這一層：每綁上一份就照它的解鎖秒數重新倒數</summary>
    public SettingsPanel()
    {
        InitializeComponent();

        clock.Tick += (_, _) => Tick();
        DataContextChanged += (_, _) =>
        {
            until = DateTime.Now.AddSeconds(Model.tools.Select(one => one.seconds).DefaultIfEmpty(0).First());
            clock.IsEnabled = Model.tools.Any(one => one.open);
            Left.Text = Remaining();
        };
    }

    #region 設定

    /// <summary>打開設定：停在關於本軟體那一節，搜尋框是空的</summary>
    public void Open()
    {
        DataContext = service.LoadSettings(string.Empty, Opening, [], null, null, null);

        Jump();
    }

    /// <summary>搜尋設定（不分大小寫，值與按鈕上的字也搜得到）：選中的那一節不在這次搜到的節裡就落到第一節；看工具時那支工具自己的設定畫面跟著篩（SettingsLogic 交字給它）</summary>
    private void Find(object sender, TextChangedEventArgs e)
    {
        DataContext = service.LoadSettings(((TextBox)sender).Text, Model.section, Model.shut, Model.screen, null, null);
    }

    /// <summary>清除搜尋</summary>
    private void Clear(object sender, RoutedEventArgs e)
    {
        DataContext = service.LoadSettings(string.Empty, Model.section, Model.shut, Model.screen, null, null);
    }

    /// <summary>展開或收起一個分類</summary>
    private void Twist(object sender, RoutedEventArgs e)
    {
        var area = $"{((FrameworkElement)sender).Tag}";
        var shut = Model.shut.Contains(area) ? Model.shut.Where(one => one != area).ToList() : [.. Model.shut, area];

        DataContext = service.LoadSettings(Model.query, Model.section, shut, Model.screen, null, null);
    }

    /// <summary>點左邊的一節：整頁捲到它那一段；點一支工具：掛上那支工具自己的設定畫面</summary>
    private void PickSection(object sender, RoutedEventArgs e)
    {
        // 第一步：點的是哪一節；工具的那一節建立那支工具自己的設定畫面，不是工具的那一節沒有
        var section = $"{((FrameworkElement)sender).Tag}";
        var screen = new[] { section }.Where(one => one.StartsWith($"{SettingsLogic.Tools}:")).SelectMany(one => service.LoadScreen(one[(SettingsLogic.Tools.Length + 1)..])).FirstOrDefault();

        // 第二步：照 vw_setting 重讀，金鑰框清空
        DataContext = service.LoadSettings(Model.query, section, Model.shut, screen, null, null);
        Code.Clear();

        // 第三步：整頁捲到那一節
        Jump();
    }

    /// <summary>切一個開關：寫一次改值，當場照新的值套用</summary>
    private void Flip(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;

        service.LoadChanged($"{box.Tag}", box.IsChecked == true, null, null, 0);
        Changed?.Invoke(this, EventArgs.Empty);

        Repaint(null);
    }

    /// <summary>選一個選項：使用者在下拉裡選了才寫（重讀時帶出現在的值不算）</summary>
    private void Choose(object sender, SelectionChangedEventArgs e)
    {
        var box = (ComboBox)sender;

        new[] { box }.Where(one => one.IsDropDownOpen || one.IsKeyboardFocusWithin).SelectMany(_ => e.AddedItems.OfType<SettingsLogic.OptionItem>()).ToList().ForEach(one =>
        {
            service.LoadChanged($"{box.Tag}", null, one.number, null, 0);
            Changed?.Invoke(this, EventArgs.Empty);

            // 下拉這一次的選取還沒結束，等它結束再重讀
            Dispatcher.BeginInvoke(() => Repaint(null));
        });
    }

    /// <summary>選擇資料夾：Windows 的選資料夾視窗，選了就寫一次改值；換的是封存資料夾就先把已封存的檔搬過去（記進日誌），搬不成不改，原因寫在那一項下面</summary>
    private void Browse(object sender, RoutedEventArgs e)
    {
        // 第一步：選資料夾
        var key = $"{((FrameworkElement)sender).Tag}";
        var owner = new WindowInteropHelper(Window.GetWindow(this)!).Handle;
        var now = Model.page.Where(one => one.setting_key == key).Select(one => one.path).FirstOrDefault() ?? string.Empty;
        var folder = Contract.Folder.Pick(owner, now);
        var chosen = new[] { folder }.Where(one => one.Length > 0 && !string.Equals(one, now, StringComparison.OrdinalIgnoreCase)).ToList();

        // 第二步：封存資料夾先把封存檔搬過去，搬好才改；其他的直接改
        var moved = chosen.Where(_ => key == SettingsLogic.Shelf).Select(one => Moved(now, one)).FirstOrDefault();

        // 封存資料夾的改值記成換封存資料夾那個動作做的（日誌併成一筆）
        chosen.Where(_ => moved is null || moved.kind == "success").ToList().ForEach(one => service.LoadChanged(key, null, null, one, moved?.start_id ?? 0));
        chosen.Where(_ => moved is null || moved.kind == "success").Take(1).ToList().ForEach(_ => Changed?.Invoke(this, EventArgs.Empty));

        // 第三步：照 vw_setting 重讀
        Repaint(moved);
    }

    /// <summary>回復建議值（一項）；封存資料夾先把封存檔搬回建議的資料夾，搬好才改</summary>
    private void Restore(object sender, RoutedEventArgs e)
    {
        // 第一步：封存資料夾先搬封存檔
        var key = $"{((FrameworkElement)sender).Tag}";
        var moved = Model.page.Where(one => key == SettingsLogic.Shelf && one.setting_key == key).Select(one => Moved(one.path, one.fallback_path)).FirstOrDefault();

        // 第二步：改回建議值
        new[] { key }.Where(_ => moved is null || moved.kind == "success").ToList().ForEach(one =>
        {
            service.LoadRestored(one, moved?.start_id ?? 0);
            Changed?.Invoke(this, EventArgs.Empty);
        });

        Repaint(moved);
    }

    /// <summary>按全部回復建議值：先問一次（寫明會重設什麼），按「全部回復」才做</summary>
    private void AskRevert(object sender, RoutedEventArgs e)
    {
        // 打開才把鍵盤交給「全部回復」（Enter 就做、Esc 收起）；收起時不搶焦點
        Confirm.Visibility = Confirm.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        new[] { Confirm.Visibility }.Where(one => one == Visibility.Visible).ToList().ForEach(_ =>
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() => ConfirmRevert.Focus())));
    }

    /// <summary>不回復：收起確認框</summary>
    private void CancelRevert(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Confirm.Visibility = Visibility.Collapsed;
    }

    /// <summary>點在確認框裡面：不收起</summary>
    private void KeepOpen(object sender, MouseButtonEventArgs e) =>
        e.Handled = true;

    /// <summary>全部回復建議值：封存資料夾改過就先把封存檔搬回建議的資料夾，接著每一項改回建議值（記進日誌）；按鈕換成已回復並留著，之後再改任何一項才換回來</summary>
    private void RevertAll(object sender, RoutedEventArgs e)
    {
        // 第一步：收起確認框，記開始
        Confirm.Visibility = Visibility.Collapsed;

        var act = App.Actions.Start("全部回復建議值", "SettingsLogic.RevertAll");

        try
        {
            // 第二步：封存資料夾改過就先搬封存檔；搬不成就不回復，原因寫在那一項下面
            var moved = Model.page.Where(one => one.setting_key == SettingsLogic.Shelf && one.moved).Select(one => Moved(one.path, one.fallback_path)).FirstOrDefault();

            // 第三步：每一項改回建議值
            new[] { moved }.Where(one => one is null || one.kind == "success").ToList().ForEach(_ =>
            {
                service.LoadReverted(Journal.StartOf(act));
                Changed?.Invoke(this, EventArgs.Empty);
            });

            new[] { moved }.Where(one => one is null || one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { moved }.OfType<SettingsLogic.Answer>().Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));

            Repaint(moved);
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>開啟資料夾（已封存）：在檔案總管打開封存資料夾</summary>
    private void OpenFolder(object sender, RoutedEventArgs e) =>
        Contract.Folder.Show(archive.LoadFolder());

    /// <summary>輸入工具金鑰解鎖：配得上就解鎖它的設定；配不上原因寫在金鑰框下面，金鑰框清空（記進日誌，不記金鑰）</summary>
    private void Unlock(object sender, RoutedEventArgs e) =>
        Unlocked($"{((FrameworkElement)sender).Tag}");

    /// <summary>在金鑰框按 Enter 就是按解鎖</summary>
    private void CodeKey(object sender, KeyEventArgs e) =>
        new[] { e.Key }.Where(one => one == Key.Enter).SelectMany(_ => Model.tools).ToList().ForEach(one =>
        {
            e.Handled = true;

            Unlocked(one.tool_no);
        });

    /// <summary>不等時間到，現在就鎖定</summary>
    private void Relock(object sender, RoutedEventArgs e)
    {
        service.LoadLocked($"{((FrameworkElement)sender).Tag}");

        Repaint(null);
    }

    /// <summary>關掉設定</summary>
    private void Close(object sender, RoutedEventArgs e) =>
        Leave();

    /// <summary>點對話框以外的地方就關掉</summary>
    private void Dismiss(object sender, MouseButtonEventArgs e) =>
        new[] { e.OriginalSource }.Where(one => one == sender).ToList().ForEach(_ => Leave());

    /// <summary>按 Esc：確認框開著先收確認框；下拉開著先收下拉（下拉自己處理）；否則關掉設定</summary>
    private void Escape(object sender, KeyEventArgs e) =>
        new[] { e.Key }.Where(one => one == Key.Escape).ToList().ForEach(_ =>
        {
            var asking = Confirm.Visibility == Visibility.Visible;

            e.Handled = true;

            new[] { asking }.Where(one => one).ToList().ForEach(_ => Confirm.Visibility = Visibility.Collapsed);
            new[] { asking }.Where(one => !one).ToList().ForEach(_ => Leave());
        });

    #endregion

    #region 動作裡的一步

    /// <summary>解鎖一支工具的設定：驗金鑰、記一次解鎖，原因或倒數照 vw_setting 重讀；金鑰框清空</summary>
    /// <param name="toolNo">那一支工具的代碼</param>
    private void Unlocked(string toolNo)
    {
        var name = Model.tools.Select(one => one.label).DefaultIfEmpty(toolNo).First();
        var act = new Journal { ToolNo = toolNo }.Start("解鎖工具設定", "SettingsLogic.Unlock", ("工具", name));

        try
        {
            var answer = service.LoadUnlocked(toolNo, Code.Password, Journal.StartOf(act));

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));

            DataContext = service.LoadSettings(Model.query, Model.section, Model.shut, Model.screen, answer, null);
            Code.Clear();
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>換封存資料夾：已封存的檔搬過去（記進日誌）；回搬的結果與這個動作開始那一筆的流水號（接著寫的改值帶著它，日誌併成一筆）</summary>
    /// <param name="from">現在的封存資料夾</param>
    /// <param name="to">新的封存資料夾</param>
    private SettingsLogic.Answer Moved(string from, string to)
    {
        var act = App.Actions.Start("換封存資料夾", "ArchiveLogic.Move", ("從", from), ("到", to));

        try
        {
            var answer = archive.LoadMoved(to);

            new[] { answer }.Where(one => one.kind == "success").ToList().ForEach(_ => act.Done());
            // 搬不成：搬到一半出的錯連整條呼叫堆疊一起記，沒有（新資料夾已經有同名的檔）就記原因
            answer.faults.Take(1).ToList().ForEach(act.Fail);
            new[] { answer }.Where(one => one.kind != "success").ToList().ForEach(one => act.Fail(one.message));

            return new SettingsLogic.Answer { kind = answer.kind, message = answer.kind == "success" ? answer.message : $"封存檔沒有搬過去，封存資料夾沒有改：{answer.message}", start_id = Journal.StartOf(act) };
        }
        catch (Exception error)
        {
            act.Fail(error);
            throw;
        }
    }

    /// <summary>收起這一層：工具的設定畫面拿下來，交給主視窗收起</summary>
    private void Leave()
    {
        Confirm.Visibility = Visibility.Collapsed;
        DataContext = service.LoadSettings(string.Empty, Opening, [], null, null, null);
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>改了一項、鎖定之後：照 vw_setting 重讀，整頁停在原本捲到的地方</summary>
    /// <param name="moved">換封存資料夾的結果；沒換是 null</param>
    private void Repaint(SettingsLogic.Answer? moved)
    {
        var offset = Page.VerticalOffset;

        DataContext = service.LoadSettings(Model.query, Model.section, Model.shut, Model.screen, null, moved);

        Page.UpdateLayout();
        Page.ScrollToVerticalOffset(offset);
    }

    /// <summary>整頁捲到選中那一節的標題；看工具時不捲</summary>
    private void Jump()
    {
        Page.UpdateLayout();

        Model.page.Where(one => one.type == "section" && one.section == Model.section).Take(1)
            .Select(one => Rows.ItemContainerGenerator.ContainerFromItem(one))
            .OfType<FrameworkElement>()
            .ToList()
            .ForEach(one => Page.ScrollToVerticalOffset(Math.Max(0, one.TranslatePoint(new Point(0, 0), Rows).Y - 4)));
    }

    /// <summary>倒數走一秒：寫還剩多久；到了照 vw_setting 重讀（就是鎖定的樣子）</summary>
    private void Tick()
    {
        Left.Text = Remaining();

        new[] { until }.Where(one => one <= DateTime.Now).ToList().ForEach(_ =>
        {
            clock.Stop();
            Repaint(null);
        });
    }

    /// <summary>還剩多久：M:SS</summary>
    private string Remaining()
    {
        var left = Math.Max(0, (int)Math.Ceiling((until - DateTime.Now).TotalSeconds));

        return $"{left / 60}:{(left % 60).ToString("00", CultureInfo.InvariantCulture)}";
    }

    #endregion

    #region 對照

    /// <summary>打開設定時停在哪一節</summary>
    private const string Opening = "about";

    #endregion
}
