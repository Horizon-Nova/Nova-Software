using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace HelixStudio.Contract;

/// <summary>點得到的東西的回饋：滑鼠移上去疊一層黑 6%（80 毫秒），按下疊黑 10%、同時整個縮到 97%（100 毫秒）</summary>
/// <remarks>
/// 平台與每一支工具共用這一份，數值照畫布「共用 › 設計基準」的回饋那一組（hover、hover-time、press、press-scale、press-time）。
/// 放進按鈕的樣板裡、蓋在底色上面、字的下面，它自己認外面那一顆（樣板的主人；不在樣板裡時是 <see cref="Host"/> 或上一層）：
/// <code>
/// &lt;ControlTemplate TargetType="Button"&gt;
///     &lt;Grid&gt;
///         &lt;Border CornerRadius="4" Background="{TemplateBinding Background}" /&gt;
///         &lt;hx:Feedback CornerRadius="4" /&gt;
///         &lt;ContentPresenter /&gt;
///     &lt;/Grid&gt;
/// &lt;/ControlTemplate&gt;
/// </code>
/// 只疊色、不縮（例：表格的一列、位置夠擠的地方）就寫 <c>Shrink="False"</c>；<c>On="False"</c> 是整個不作用（樣板共用、由外面決定要不要回饋時綁它）。
/// 不能按的（IsEnabled 是 false）不回饋。系統關掉動畫時直接換成那個樣子，不漸變。
/// 沒有放它的樣板不受影響：既有的畫面要不要用，由那個畫面自己的樣板決定。
/// </remarks>
public class Feedback : Border
{
    /// <summary>滑鼠移上去疊的那一層有多深：黑 6%</summary>
    private const double Hover = 0.06;

    /// <summary>按下疊的那一層有多深：黑 10%</summary>
    private const double Press = 0.10;

    /// <summary>按下縮到多大</summary>
    private const double Small = 0.97;

    /// <summary>滑鼠移上去的漸變</summary>
    private static readonly Duration HoverTime = TimeSpan.FromMilliseconds(80);

    /// <summary>按下的漸變</summary>
    private static readonly Duration PressTime = TimeSpan.FromMilliseconds(100);

    /// <summary>要不要回饋；false 是整個不作用</summary>
    public static readonly DependencyProperty OnProperty =
        DependencyProperty.Register(nameof(On), typeof(bool), typeof(Feedback), new PropertyMetadata(true, (d, _) => ((Feedback)d).Show()));

    /// <summary>按下要不要縮；false 是只疊色</summary>
    public static readonly DependencyProperty ShrinkProperty =
        DependencyProperty.Register(nameof(Shrink), typeof(bool), typeof(Feedback), new PropertyMetadata(true));

    /// <summary>外面說它正被按著：按下那一刻整排重畫、換上來的這一顆沒聽到按下時用（表頭）</summary>
    public static readonly DependencyProperty HeldProperty =
        DependencyProperty.Register(nameof(Held), typeof(bool), typeof(Feedback), new PropertyMetadata(false, (d, _) => ((Feedback)d).Show()));

    /// <summary>回饋的是哪一個；沒給是樣板的主人，再沒有是上一層</summary>
    public static readonly DependencyProperty HostProperty =
        DependencyProperty.Register(nameof(Host), typeof(FrameworkElement), typeof(Feedback), new PropertyMetadata(null, (d, _) => ((Feedback)d).Hook()));

    /// <summary>按下時縮的那一個變形；掛在外面那一顆上</summary>
    private readonly ScaleTransform scale = new(1, 1);

    /// <summary>正在聽的那一個</summary>
    private FrameworkElement? heard;

    /// <summary>滑鼠按在它上面還沒放開</summary>
    private bool held;

    /// <summary>備好那一層：黑色、平常看不到、不擋滑鼠</summary>
    public Feedback()
    {
        Background = Brushes.Black;
        Opacity = 0;
        IsHitTestVisible = false;
        Loaded += (_, _) => Hook();
        Unloaded += (_, _) => Unhook();
    }

    /// <summary>要不要回饋</summary>
    public bool On
    {
        get => (bool)GetValue(OnProperty);
        set => SetValue(OnProperty, value);
    }

    /// <summary>按下要不要縮</summary>
    public bool Shrink
    {
        get => (bool)GetValue(ShrinkProperty);
        set => SetValue(ShrinkProperty, value);
    }

    /// <summary>外面說它正被按著</summary>
    public bool Held
    {
        get => (bool)GetValue(HeldProperty);
        set => SetValue(HeldProperty, value);
    }

    /// <summary>回饋的是哪一個</summary>
    public FrameworkElement? Host
    {
        get => (FrameworkElement?)GetValue(HostProperty);
        set => SetValue(HostProperty, value);
    }

    /// <summary>開始聽外面那一顆的滑鼠與按下</summary>
    private void Hook()
    {
        Unhook();

        // 回饋的是哪一個：指定的、樣板的主人、上一層
        heard = Host ?? TemplatedParent as FrameworkElement ?? VisualTreeHelper.GetParent(this) as FrameworkElement;

        if (heard is null || !IsLoaded)
        {
            heard = null;
            return;
        }

        heard.MouseEnter += Moved;
        heard.MouseLeave += Moved;
        heard.PreviewMouseLeftButtonDown += Pressed;
        heard.PreviewMouseLeftButtonUp += Released;
        heard.LostMouseCapture += Released;
        heard.IsEnabledChanged += Enabled;

        // 按鈕用鍵盤按（空白鍵）也算按下
        if (heard is ButtonBase)
        {
            DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ButtonBase)).AddValueChanged(heard, Changed);
        }

        // 一出來就是按著的（重畫換上來的那一顆）：從滑鼠在上面的深淺接著變深，不從看不到開始
        if (Held && On && heard.IsEnabled)
        {
            Opacity = Hover;
        }

        Show();
    }

    /// <summary>不再聽</summary>
    private void Unhook()
    {
        if (heard is null)
        {
            return;
        }

        heard.MouseEnter -= Moved;
        heard.MouseLeave -= Moved;
        heard.PreviewMouseLeftButtonDown -= Pressed;
        heard.PreviewMouseLeftButtonUp -= Released;
        heard.LostMouseCapture -= Released;
        heard.IsEnabledChanged -= Enabled;

        if (heard is ButtonBase)
        {
            DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ButtonBase)).RemoveValueChanged(heard, Changed);
        }

        heard = null;
        held = false;
    }

    private void Moved(object sender, System.Windows.Input.MouseEventArgs e)
    {
        held = held && heard?.IsMouseOver == true;
        Show();
    }

    private void Pressed(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        held = true;
        Show();
    }

    private void Released(object sender, System.Windows.Input.MouseEventArgs e)
    {
        held = false;
        Show();
    }

    private void Enabled(object sender, DependencyPropertyChangedEventArgs e) => Show();

    private void Changed(object? sender, EventArgs e) => Show();

    /// <summary>照現在的樣子（平常、滑鼠在上面、按下）換那一層的深淺與大小</summary>
    private void Show()
    {
        if (heard is null)
        {
            return;
        }

        var live = On && heard.IsEnabled;
        var down = live && (held || Held || heard is ButtonBase { IsPressed: true });
        var over = live && heard.IsMouseOver;
        var depth = down ? Press : over ? Hover : 0;
        var size = down && Shrink ? Small : 1;
        var time = down || scale.ScaleX != 1 ? PressTime : HoverTime;

        // 要縮的時候才把變形掛上去（外面那一顆原本的變形不動它）
        if (size != 1 && heard.RenderTransform != scale)
        {
            heard.RenderTransformOrigin = new Point(0.5, 0.5);
            heard.RenderTransform = scale;
        }

        // 系統關掉動畫：直接換
        if (!SystemParameters.ClientAreaAnimation)
        {
            BeginAnimation(OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            Opacity = depth;
            scale.ScaleX = size;
            scale.ScaleY = size;
            return;
        }

        BeginAnimation(OpacityProperty, new DoubleAnimation(depth, time));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(size, PressTime));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(size, PressTime));
    }
}
