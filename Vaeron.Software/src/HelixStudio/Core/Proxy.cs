using System.Windows;

namespace HelixStudio.Core;

/// <summary>放在資源裡的一份 Model：資源跟著視窗拿到 DataContext，清單裡固定那幾格與跟著 Model 增減的那幾格（CompositeCollection）都從這裡綁同一份</summary>
/// <remarks>CompositeCollection 不在畫面樹上，拿不到 DataContext，所以經過這一份。</remarks>
public class Proxy : Freezable
{
    /// <summary>綁著的那一份 Model</summary>
    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>Data 的相依屬性</summary>
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(object), typeof(Proxy));

    /// <summary>Freezable 要的：新的一份</summary>
    protected override Freezable CreateInstanceCore() =>
        new Proxy();
}
