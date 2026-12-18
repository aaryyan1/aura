using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Aura.Core;

namespace Aura.UI;

/// <summary>
/// macOS grouped <c>Form</c> building blocks (formStyle(.grouped), dark): a titled scrolling page, rounded section
/// boxes with hairline dividers, a header above and a footer below, and the standard controls in rows.
/// </summary>
public static class MacForm
{
    public static readonly Brush Label = Freeze(new SolidColorBrush(Color.FromArgb(242, 255, 255, 255)));
    public static readonly Brush Secondary = Freeze(new SolidColorBrush(Color.FromArgb(153, 235, 235, 245)));
    public static readonly Brush GroupFill = Freeze(new SolidColorBrush(Color.FromArgb(13, 255, 255, 255)));
    public static readonly Brush GroupStroke = Freeze(new SolidColorBrush(Color.FromArgb(15, 255, 255, 255)));
    public static readonly Brush Divider = Freeze(new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)));
    public static readonly Brush Accent = Freeze(new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)));
    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    public static TextBlock Text(string s, double size = 13, Brush? brush = null, FontWeight? weight = null) => new()
    {
        Text = s, FontSize = size, Foreground = brush ?? Label, FontWeight = weight ?? FontWeights.Normal, FontFamily = Ui.UiFont,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>The page: the navigation title in the title bar and a scrolling column of sections.</summary>
    public static (Grid root, StackPanel column) Page(string title)
    {
        var root = new Grid { Background = Brushes.Transparent };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(NowPlayingPage.TitleBar + 12) });
        root.RowDefinitions.Add(new RowDefinition());
        var t = Text(title, 15, Label, FontWeights.Bold);
        t.Margin = new Thickness(22, 4, 0, 0);
        root.Children.Add(t);
        var col = new StackPanel { Margin = new Thickness(20, 0, 20, 24) };
        var sv = new ScrollViewer { Content = col, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        Grid.SetRow(sv, 1);
        root.Children.Add(sv);
        return (root, col);
    }

    /// <summary>A Form section. Add rows with <see cref="Section.Add"/>; dividers are inserted between them.</summary>
    public sealed class Section : StackPanel
    {
        private readonly StackPanel _rows = new();
        public Section(string? header, string? footer = null)
        {
            Margin = new Thickness(0, 0, 0, 20);
            if (header != null)
            {
                var h = Text(header, 13, Label, FontWeights.SemiBold);
                h.Margin = new Thickness(10, 0, 0, 8);
                Children.Add(h);
            }
            Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = GroupFill, BorderBrush = GroupStroke, BorderThickness = new Thickness(1), Child = _rows });
            if (footer != null)
            {
                var f = Text(footer, 12, Secondary);
                f.TextWrapping = TextWrapping.Wrap;
                f.TextTrimming = TextTrimming.None;
                f.Margin = new Thickness(10, 7, 10, 0);
                Children.Add(f);
            }
        }

        public T Add<T>(T row) where T : FrameworkElement
        {
            if (_rows.Children.Count > 0) _rows.Children.Add(new Rectangle { Height = 1, Fill = Divider, Margin = new Thickness(10, 0, 10, 0) });
            var host = new Border { Padding = new Thickness(10, 7, 10, 7), MinHeight = 38, Child = row };
            _rows.Children.Add(host);
            return row;
        }

        /// <summary>Show or hide a row together with its divider.</summary>
        public static void SetRowVisible(FrameworkElement row, bool visible)
        {
            if (row.Parent is not Border host || host.Parent is not StackPanel rows) return;
            host.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            int i = rows.Children.IndexOf(host);
            if (i > 0 && rows.Children[i - 1] is Rectangle div) div.Visibility = host.Visibility;
        }
    }

    /// <summary>A label on the left and a control on the right.</summary>
    public static Grid Row(string label, UIElement control, double controlWidth = double.NaN)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Text(label));
        if (control is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Center;
            fe.HorizontalAlignment = HorizontalAlignment.Right;
            if (!double.IsNaN(controlWidth)) fe.Width = controlWidth;
        }
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    /// <summary>Toggle (switch style) bound to a bool setting.</summary>
    public static Grid Toggle(string label, string prop, object? source = null)
    {
        var sw = new CheckBox { Width = 32, Height = 18 };
        sw.SetResourceReference(FrameworkElement.StyleProperty, "MacSwitch");
        sw.SetBinding(ToggleButton.IsCheckedProperty, new Binding(prop) { Source = source ?? AppSettings.Shared, Mode = BindingMode.TwoWay });
        var row = Row(label, sw);
        row.Background = Brushes.Transparent;
        row.Cursor = Cursors.Hand;
        row.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not CheckBox && !IsInside(e.OriginalSource as DependencyObject, sw)) sw.IsChecked = !sw.IsChecked; };
        return row;
    }

    private static bool IsInside(DependencyObject? d, DependencyObject target)
    {
        for (; d != null; d = VisualTreeHelper.GetParent(d)) if (d == target) return true;
        return false;
    }

    /// <summary>LabeledSlider: title 90 wide, slider, value 60 wide in secondary monospaced digits.</summary>
    public static Grid Slider(string title, string prop, double min, double max, Func<double, string> format)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        g.Children.Add(Text(title));
        var s = new System.Windows.Controls.Slider { Minimum = min, Maximum = max, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        s.SetResourceReference(FrameworkElement.StyleProperty, "MacSlider");
        s.SetBinding(RangeBase.ValueProperty, new Binding(prop) { Source = AppSettings.Shared, Mode = BindingMode.TwoWay });
        Grid.SetColumn(s, 1);
        g.Children.Add(s);
        var v = Text(format(s.Value), 13, Secondary);
        v.FontFeatures();
        v.HorizontalAlignment = HorizontalAlignment.Right;
        s.ValueChanged += (_, _) => v.Text = format(s.Value);
        Grid.SetColumn(v, 2);
        g.Children.Add(v);
        return g;
    }

    /// <summary>Picker in the default (pop-up menu) style.</summary>
    public static Grid Picker<T>(string label, IEnumerable<T> items, Func<T, string> name, Func<T> get, Action<T> set, Func<T, FontFamily?>? font = null) where T : notnull
    {
        var cb = new ComboBox { MinWidth = 150 };
        cb.SetResourceReference(FrameworkElement.StyleProperty, "MacPopup");
        foreach (var it in items)
        {
            var item = new ComboBoxItem { Content = name(it), Tag = it };
            if (font?.Invoke(it) is FontFamily ff) item.FontFamily = ff;
            item.SetResourceReference(FrameworkElement.StyleProperty, "MacMenuItem");
            cb.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(it, get())) cb.SelectedItem = item;
        }
        cb.SelectionChanged += (_, _) => { if (cb.SelectedItem is ComboBoxItem { Tag: T v }) set(v); };
        return Row(label, cb);
    }

    /// <summary>Picker in segmented style.</summary>
    public static Grid Segmented<T>(string label, IEnumerable<T> items, Func<T, string> name, Func<T> get, Action<T> set) where T : notnull
    {
        var bar = new Border { CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)), Padding = new Thickness(2) };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var buttons = new List<(Border b, T v)>();
        void Sync()
        {
            foreach (var (b, v) in buttons)
            {
                bool on = EqualityComparer<T>.Default.Equals(v, get());
                b.Background = on ? new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)) : Brushes.Transparent;
            }
        }
        foreach (var it in items)
        {
            var b = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(12, 3, 12, 3), Cursor = Cursors.Hand, Child = Text(name(it), 13) };
            var v = it;
            b.MouseLeftButtonUp += (_, _) => { set(v); Sync(); };
            buttons.Add((b, v));
            sp.Children.Add(b);
        }
        bar.Child = sp;
        Sync();
        AppSettings.Shared.PropertyChanged += (_, _) => Sync();
        return Row(label, bar);
    }

    /// <summary>ColorPicker row: label and a colour well.</summary>
    public static Grid ColorWell(string label, string prop)
    {
        var s = AppSettings.Shared;
        string Get() => (string)typeof(AppSettings).GetProperty(prop)!.GetValue(s)!;
        var well = new Border { Width = 44, Height = 22, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), Padding = new Thickness(3), Cursor = Cursors.Hand, Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)) };
        var swatch = new Border { CornerRadius = new CornerRadius(3) };
        well.Child = swatch;
        void Sync() => swatch.Background = new SolidColorBrush(AppSettings.ParseHex(Get()));
        Sync();
        s.PropertyChanged += (_, e) => { if (e.PropertyName == prop) Sync(); };
        well.MouseLeftButtonUp += (_, _) =>
        {
            using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.ColorTranslator.FromHtml(Get()) };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                typeof(AppSettings).GetProperty(prop)!.SetValue(s, $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}");
        };
        return Row(label, well);
    }

    /// <summary>A bordered push button (macOS default button style).</summary>
    public static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left };
        b.SetResourceReference(FrameworkElement.StyleProperty, "MacButton");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Secondary .callout text inside a section.</summary>
    public static TextBlock Note(string text)
    {
        var t = Text(text, 12, Secondary);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        return t;
    }
}
