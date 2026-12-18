using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Aura.Core;

namespace Aura.UI;

/// <summary>Fonts bundled in Assets/Fonts (SIL OFL), standing in for the Mac's SF Rounded and friends.</summary>
public static class Fonts
{
    private static readonly Uri Base = new("pack://application:,,,/");
    private static readonly Dictionary<string, FontFamily> Cache = new();
    public static FontFamily Get(string family)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(family, out var f))
                Cache[family] = f = new FontFamily(Base, "./Assets/Fonts/#" + family + ", Segoe UI");
            return f;
        }
    }
    /// <summary>SF Rounded on the Mac: titles, lyrics.</summary>
    public static FontFamily Rounded => Get("Nunito");
}

/// <summary>Small factory helpers so pages can be built in code with the shared theme.</summary>
public static class Ui
{
    public static Brush Res(string key) => (Brush)Application.Current.Resources[key];
    public static FontFamily IconFont => (FontFamily)Application.Current.Resources["IconFont"];
    public static FontFamily UiFont => (FontFamily)Application.Current.Resources["UiFont"];
    public static FontFamily DisplayFont => (FontFamily)Application.Current.Resources["DisplayFont"];

    public static TextBlock Text(string text, double size = 14, FontWeight? weight = null, string brush = "TextBrush")
    {
        var t = new TextBlock
        {
            Text = text, FontSize = size, FontFamily = UiFont, FontWeight = weight ?? FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static TextBlock Icon(string glyph, double size = 16, string brush = "TextBrush")
    {
        var t = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static Button IconButton(string glyph, Action click, string? tip = null, double size = 16)
    {
        var b = new Button { Content = glyph, FontSize = size };
        b.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
        b.Click += (_, _) => click();
        if (tip != null) b.ToolTip = tip;
        return b;
    }

    public static Button Pill(string text, Action click, string? glyph = null)
    {
        object content = text;
        if (glyph != null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Icon(glyph, 13));
            var t = Text(text, 13);
            t.Margin = new Thickness(8, 0, 0, 0);
            sp.Children.Add(t);
            content = sp;
        }
        var b = new Button { Content = content };
        b.SetResourceReference(FrameworkElement.StyleProperty, "PillButton");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A switch bound to a bool settings property.</summary>
    public static CheckBox Switch(string label, string settingsProperty, string? detail = null)
    {
        var cb = new CheckBox();
        cb.SetResourceReference(FrameworkElement.StyleProperty, "Switch");
        if (detail == null) cb.Content = label;
        else
        {
            var sp = new StackPanel();
            sp.Children.Add(Text(label, 14));
            var d = Text(detail, 12, null, "TextFaintBrush");
            d.TextWrapping = TextWrapping.Wrap;
            d.TextTrimming = TextTrimming.None;
            sp.Children.Add(d);
            cb.Content = sp;
        }
        cb.SetBinding(ToggleButton.IsCheckedProperty, new Binding(settingsProperty) { Source = AppSettings.Shared, Mode = BindingMode.TwoWay });
        return cb;
    }

    /// <summary>A labelled slider bound to a double settings property, with its value shown on the right.</summary>
    public static FrameworkElement Slider(string label, string settingsProperty, double min, double max, Func<double, string> format, double step = 0)
    {
        var g = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        var l = Text(label, 14);
        l.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(l);
        var s = new Slider { Minimum = min, Maximum = max, VerticalAlignment = VerticalAlignment.Center };
        if (step > 0) { s.TickFrequency = step; s.IsSnapToTickEnabled = true; }
        s.SetBinding(RangeBase.ValueProperty, new Binding(settingsProperty) { Source = AppSettings.Shared, Mode = BindingMode.TwoWay });
        Grid.SetColumn(s, 1);
        g.Children.Add(s);
        var v = Text(format(s.Value), 13, null, "TextDimBrush");
        v.HorizontalAlignment = HorizontalAlignment.Right;
        v.VerticalAlignment = VerticalAlignment.Center;
        s.ValueChanged += (_, _) => v.Text = format(s.Value);
        Grid.SetColumn(v, 2);
        g.Children.Add(v);
        return g;
    }

    public static Border Card(UIElement child, double padding = 18)
    {
        var b = new Border
        {
            Child = child, CornerRadius = new CornerRadius(16), Padding = new Thickness(padding), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 16),
        };
        b.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
        return b;
    }

    public static StackPanel Section(string title, string? subtitle = null)
    {
        var sp = new StackPanel();
        var t = Text(title, 17, FontWeights.SemiBold);
        t.Margin = new Thickness(0, 0, 0, subtitle == null ? 10 : 2);
        sp.Children.Add(t);
        if (subtitle != null)
        {
            var s = Text(subtitle, 12.5, null, "TextFaintBrush");
            s.TextWrapping = TextWrapping.Wrap;
            s.TextTrimming = TextTrimming.None;
            s.Margin = new Thickness(0, 0, 0, 10);
            sp.Children.Add(s);
        }
        return sp;
    }

    /// <summary>A page with a big title and a scrolling column of cards.</summary>
    public static (ScrollViewer root, StackPanel column) Page(string title)
    {
        var col = new StackPanel { Margin = new Thickness(36, 56, 36, 36), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Stretch };
        var t = new TextBlock { Text = title, FontSize = 30, FontWeight = FontWeights.Bold, FontFamily = DisplayFont, Margin = new Thickness(0, 0, 0, 20) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        col.Children.Add(t);
        var sv = new ScrollViewer { Content = col, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        return (sv, col);
    }

    public static RadioButton Tile(object content, bool isChecked, Action onSelect, string group)
    {
        var r = new RadioButton { Content = content, IsChecked = isChecked, GroupName = group };
        r.SetResourceReference(FrameworkElement.StyleProperty, "TileToggle");
        r.Checked += (_, _) => onSelect();
        return r;
    }

    public static SolidColorBrush Brush(Color c, double opacity = 1)
    {
        var b = new SolidColorBrush(c) { Opacity = opacity };
        b.Freeze();
        return b;
    }
}
