using System.Windows;
using System.Windows.Controls;
using HelixStudio.Contract;
using HelixStudio.Logic;
using HelixStudio.Service;

namespace HelixStudio.Views;

/// <summary>工具掛載這一頁（控制器）：工具自己的畫面，或載不起來的原因；畫面照 Model（CatalogLogic.HostView）顯示</summary>
/// <remarks>工具區藏起來再顯示出來（例：關掉設定）時，掛著的工具收到「顯示出來」，自己照 vw_ 重讀。</remarks>
public partial class HostPanel : UserControl
{
    private readonly CatalogService service = new();

    /// <summary>每一支組件檔建立過的那一份畫面；同一個檔只建立一次，之後開都掛同一份</summary>
    private readonly Dictionary<string, object> screens = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>每一支組件檔這一次啟動的結果：載不起來的原因跟著它</summary>
    private readonly Dictionary<string, CatalogLogic.StartView> started = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>工具要把自己那一頁叫到前面時，平台要做的事（主視窗塞進來）</summary>
    public Action<string> Show { get; set; } = _ => { };

    /// <summary>工具要打開日誌時，平台要做的事（主視窗塞進來）：哪一支工具、是不是只看它的</summary>
    public Action<string, bool> OpenLog { get; set; } = (_, _) => { };

    /// <summary>按了回工具目錄</summary>
    public event EventHandler? Backed;

    /// <summary>按了匯入工具套件：主視窗開選檔視窗，結果寫在工具目錄</summary>
    public event EventHandler? Importing;

    /// <summary>備好這一頁</summary>
    public HostPanel()
    {
        InitializeComponent();
    }

    /// <summary>啟動一支工具（自動啟動、切成自動啟動）：建立它的畫面在背景跑，不掛上來；建立過就是那一份</summary>
    /// <param name="toolNo">這一支工具的代碼</param>
    /// <returns>它的組件檔在哪裡</returns>
    public string Start(string toolNo)
    {
        var view = service.LoadStarted(toolNo, screens.Keys);

        // 這一次才建立的：記下畫面與原因；要把自己叫到前面、要打開日誌的工具，交給它平台的那個動作
        new[] { view }.Where(one => one.fresh).ToList().ForEach(one => started[one.entry] = one);
        view.screens.ForEach(one => screens[view.entry] = one);
        view.screens.OfType<IShow>().ToList().ForEach(one => one.Show = () => Show(toolNo));
        view.screens.OfType<ILogs>().ToList().ForEach(one => one.OpenLog = mine => OpenLog(toolNo, mine));

        return view.entry;
    }

    /// <summary>開起一支工具：啟動它（建立過就是那一份），掛在這一區；載不起來就把原因擺上去</summary>
    /// <param name="toolNo">這一支工具的代碼</param>
    public void Open(string toolNo)
    {
        // 第一步：啟動它，建立過就是那一份
        var entry = Start(toolNo);

        // 第二步：它的畫面與載不起來的原因整份綁上
        DataContext = service.LoadHost(started.GetValueOrDefault(entry) ?? new CatalogLogic.StartView(), screens.GetValueOrDefault(entry));
    }

    /// <summary>回工具目錄</summary>
    private void Back(object sender, RoutedEventArgs e) =>
        Backed?.Invoke(this, EventArgs.Empty);

    /// <summary>重新匯入它的工具套件：交給主視窗</summary>
    private void Import(object sender, RoutedEventArgs e) =>
        Importing?.Invoke(this, EventArgs.Empty);
}
