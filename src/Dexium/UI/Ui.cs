using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Dexium.UI;

/// <summary>Palette and small factory helpers for the code-built UI.</summary>
internal static class Ui
{
    public static readonly Color Background = Color.FromArgb(0xFF, 0x0B, 0x0F, 0x17);
    public static readonly Color Surface = Color.FromArgb(0xFF, 0x15, 0x1B, 0x26);
    public static readonly Color SurfaceRaised = Color.FromArgb(0xFF, 0x1D, 0x25, 0x33);
    public static readonly Color Stroke = Color.FromArgb(0xFF, 0x2A, 0x34, 0x45);
    public static readonly Color Accent = Color.FromArgb(0xFF, 0x3D, 0x7C, 0xFF);
    public static readonly Color TextPrimary = Color.FromArgb(0xFF, 0xF2, 0xF5, 0xFA);
    public static readonly Color TextSecondary = Color.FromArgb(0xFF, 0x9A, 0xA6, 0xB8);
    public static readonly Color Good = Color.FromArgb(0xFF, 0x34, 0xC7, 0x7B);
    public static readonly Color Warning = Color.FromArgb(0xFF, 0xF5, 0xB7, 0x40);
    public static readonly Color Bad = Color.FromArgb(0xFF, 0xF0, 0x5A, 0x5A);
    public static readonly Color Idle = Color.FromArgb(0xFF, 0x6B, 0x77, 0x8A);

    public static SolidColorBrush Brush(Color c) => new(c);

    public static TextBlock Text(string text, double size = 14, Color? color = null, bool bold = false, bool wrap = true) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = Brush(color ?? TextPrimary),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = wrap ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
    };

    public static TextBlock Secondary(string text, double size = 13) => Text(text, size, TextSecondary);

    public static Border Card(UIElement content, double padding = 22) => new()
    {
        Background = Brush(Surface),
        BorderBrush = Brush(Stroke),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(padding),
        Child = content,
    };

    public static StackPanel Stack(double spacing = 10, Orientation orientation = Orientation.Vertical, params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = spacing, Orientation = orientation };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    public static Button Button(string label, RoutedEventHandler onClick, bool primary = false)
    {
        var button = new Button
        {
            Content = label,
            Padding = new Thickness(16, 8, 16, 8),
            CornerRadius = new CornerRadius(8),
            Foreground = Brush(TextPrimary),
            Background = Brush(primary ? Accent : SurfaceRaised),
            BorderBrush = Brush(primary ? Accent : Stroke),
        };
        button.Click += onClick;
        return button;
    }

    /// <summary>A status line: colored dot + text.</summary>
    public static (StackPanel Panel, Windows.UI.Xaml.Shapes.Ellipse Dot, TextBlock Label) StatusLine()
    {
        var dot = new Windows.UI.Xaml.Shapes.Ellipse { Width = 10, Height = 10, Fill = Brush(Idle), VerticalAlignment = VerticalAlignment.Center };
        var label = Text("", 14, bold: true);
        label.VerticalAlignment = VerticalAlignment.Center;
        var panel = Stack(8, Orientation.Horizontal, dot, label);
        return (panel, dot, label);
    }

    public static TextBlock NumberedStep(int n, string text)
    {
        var tb = Secondary($"{n}.  {text}", 13.5);
        tb.Margin = new Thickness(0, 2, 0, 2);
        return tb;
    }

    public static ComboBox Combo<T>(IEnumerable<(T Value, string Label)> items, T selected, Action<T> onChanged)
    {
        var combo = new ComboBox { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (value, label) in items)
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            combo.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, selected)) combo.SelectedItem = item;
        }
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: T value }) onChanged(value);
        };
        return combo;
    }

    public static ToggleSwitch Toggle(string header, bool value, Action<bool> onChanged)
    {
        var toggle = new ToggleSwitch
        {
            Header = Secondary(header),
            IsOn = value,
            Foreground = Brush(TextPrimary),
        };
        toggle.Toggled += (_, _) => onChanged(toggle.IsOn);
        return toggle;
    }

    /// <summary>Label above a control.</summary>
    public static StackPanel Field(string label, FrameworkElement control, string? help = null)
    {
        var panel = Stack(4, Orientation.Vertical, Secondary(label, 12.5), control);
        if (help is not null)
        {
            var h = Secondary(help, 12);
            h.Opacity = 0.8;
            panel.Children.Add(h);
        }
        return panel;
    }
}
