using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MarukoToolbox.Core;

/// <summary>Shared brushes, sizes and small layout factories (the UI is built in code for brevity).</summary>
public static class S
{
    public static readonly FontFamily UiFont = new("Microsoft YaHei UI");
    public static readonly FontFamily MonoFont = new("Consolas");

    // Transparent page background lets the window backdrop (Mica) show through, like native WinUI 3 apps.
    public static readonly SolidColorBrush PageBg = new(Color.FromArgb(0, 0, 0, 0));
    public static SolidColorBrush GroupBg { get; private set; } = new(Color.FromArgb(255, 0xFD, 0xFD, 0xFD));
    public static SolidColorBrush GroupBorder { get; private set; } = new(Color.FromArgb(255, 0xE4, 0xE4, 0xE4));
    public static SolidColorBrush Hint { get; private set; } = new(Color.FromArgb(255, 0x6E, 0x6E, 0x6E));
    public static SolidColorBrush Accent { get; private set; } = new(Color.FromArgb(255, 0x00, 0x5F, 0xB8));

    /// <summary>Swaps the palette so every page built afterwards matches the current light/dark theme.</summary>
    public static void UseTheme(bool dark)
    {
        GroupBg = dark ? new SolidColorBrush(Color.FromArgb(255, 0x2C, 0x2C, 0x2C))
                       : new SolidColorBrush(Color.FromArgb(255, 0xFD, 0xFD, 0xFD));
        GroupBorder = dark ? new SolidColorBrush(Color.FromArgb(255, 0x3D, 0x3D, 0x3D))
                           : new SolidColorBrush(Color.FromArgb(255, 0xE4, 0xE4, 0xE4));
        Hint = dark ? new SolidColorBrush(Color.FromArgb(255, 0xA5, 0xA5, 0xA5))
                    : new SolidColorBrush(Color.FromArgb(255, 0x6E, 0x6E, 0x6E));
        ListBg = dark ? new SolidColorBrush(Color.FromArgb(255, 0x24, 0x24, 0x24))
                      : new SolidColorBrush(Color.FromArgb(255, 0xFF, 0xFF, 0xFF));
        Accent = new SolidColorBrush(SystemAccent(dark));

    }

    /// <summary>The user's Windows accent colour, so highlighted text matches the rest of the OS.</summary>
    public static Color SystemAccent(bool dark)
    {
        try
        {
            var ui = new Windows.UI.ViewManagement.UISettings();
            return ui.GetColorValue(dark
                ? Windows.UI.ViewManagement.UIColorType.AccentLight2
                : Windows.UI.ViewManagement.UIColorType.Accent);
        }
        catch
        {
            return Color.FromArgb(255, 0x00, 0x78, 0xD4);
        }
    }

    public const double BtnW = 84;
    public const double LabelW = 70;
    public const double FontSize = 13;

    public static SolidColorBrush ListBg { get; private set; } = new(Color.FromArgb(255, 0xFF, 0xFF, 0xFF));
}

public static class Ui
{
    public static GridLength Star(double v = 1) => new(v, GridUnitType.Star);
    public static GridLength Auto() => GridLength.Auto;
    public static GridLength Px(double v) => new(v, GridUnitType.Pixel);

    public static TextBlock Label(string text, double width = 0, bool bold = false)
    {
        var tb = new TextBlock
        {
            Text = L.T(text),
            FontSize = S.FontSize,
            FontFamily = S.UiFont,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
        };
        if (bold) tb.FontWeight = FontWeights.SemiBold;
        if (width > 0) { tb.Width = width; }
        return tb;
    }

    /// <summary>Small ⓘ glyph with a tooltip; replaces long inline explanations.</summary>
    public static FontIcon Info(string tip, double size = 13)
    {
        var icon = new FontIcon
        {
            Glyph = "\uE946",
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = size,
            Foreground = S.Hint,
            VerticalAlignment = VerticalAlignment.Center,
            // The info glyph sits a hair high inside its em box; nudge it to the optical centre.
            Margin = new Thickness(0, 2, 0, 0),
        };
        ToolTipService.SetToolTip(icon, L.T(tip));
        return icon;
    }

    /// <summary>Replaces the tooltip text of an icon created by <see cref="Info"/>.</summary>
    public static void SetTip(DependencyObject target, string tip) => ToolTipService.SetToolTip(target, tip);

    public static TextBlock Hint(string text)
    {
        var tb = Label(text);
        tb.Foreground = S.Hint;
        tb.TextWrapping = TextWrapping.Wrap;
        return tb;
    }

    public const double CtlH = 32;

    public static TextBox Text(string value = "", bool readOnly = false)
    {
        return new TextBox
        {
            Text = value,
            FontSize = S.FontSize,
            FontFamily = S.UiFont,
            Height = CtlH,
            MinHeight = CtlH,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 4, 8, 4),
            IsReadOnly = readOnly,
        };
    }

    public static TextBox MultiText(int height = 120, string font = "Consolas")
    {
        return new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = height,
            MinHeight = 60,
            FontSize = S.FontSize,
            FontFamily = new FontFamily(font),
            Padding = new Thickness(8, 6, 8, 6),
            VerticalAlignment = VerticalAlignment.Top,
        };
    }

    public static Button Btn(string text, double width = S.BtnW)
    {
        return new Button
        {
            Content = L.T(text),
            Width = width,
            FontSize = S.FontSize,
            FontFamily = S.UiFont,
            Height = CtlH,
            MinHeight = CtlH,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 4, 6, 4),
        };
    }

    /// <summary>Primary action button using WinUI 3's AccentButtonStyle so it stands out in both light and dark themes.</summary>
    public static Button AccentBtn(string text, double width = S.BtnW)
    {
        var btn = Btn(text, width);
        if (Application.Current?.Resources.TryGetValue("AccentButtonStyle", out var res) == true && res is Style style)
        {
            btn.Style = style;
        }
        else
        {
            btn.Background = S.Accent;
        }
        return btn;
    }

    public static CheckBox Chk(string text, bool value = false)
    {
        return new CheckBox
        {
            Content = L.T(text),
            IsChecked = value,
            FontSize = S.FontSize,
            FontFamily = S.UiFont,
            MinWidth = 0,
            MinHeight = CtlH,
            Padding = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
    }

    public static RadioButton Radio(string text, string group, bool value = false)
    {
        return new RadioButton
        {
            Content = L.T(text),
            GroupName = group,
            IsChecked = value,
            FontSize = S.FontSize,
            FontFamily = S.UiFont,
            MinWidth = 0,
            MinHeight = CtlH,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static ComboBox Combo(params string[] items)
    {
        var cb = new ComboBox
        {
            FontSize = S.FontSize,
            FontFamily = S.UiFont,
            MinWidth = 0,
            Height = CtlH,
            MinHeight = CtlH,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        cb.ItemTemplate = TranslatedItemTemplate();
        foreach (var i in items) cb.Items.Add(i);
        if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        return cb;
    }

    private static DataTemplate? _trTemplate;
    private static DataTemplate TranslatedItemTemplate() => _trTemplate ??= (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
        "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
        "<TextBlock Text=\"{Binding Converter={StaticResource Tr}}\" TextTrimming=\"CharacterEllipsis\" />" +
        "</DataTemplate>");

    public static NumBox Num(double value, double min = 0, double max = 100000, double step = 1, double width = 116)
    {
        return new NumBox(value)
        {
            Minimum = min,
            Maximum = max,
            Step = step,
            Width = width,
        };
    }

    public static double Val(NumBox box) => double.IsNaN(box.Value) ? 0 : box.Value;

    public static int IVal(NumBox box) => (int)Math.Round(Val(box));

    public static Grid Row(double spacing, params (GridLength w, FrameworkElement c)[] cells)
    {
        var g = new Grid { ColumnSpacing = spacing, Margin = new Thickness(0, 2, 0, 2) };
        foreach (var (w, _) in cells) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        for (int i = 0; i < cells.Length; i++)
        {
            var c = cells[i].c;
            Grid.SetColumn(c, i);
            g.Children.Add(c);
        }
        return g;
    }

    public static StackPanel HStack(double spacing, params UIElement[] items)
    {
        var p = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = spacing,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    public static StackPanel VStack(double spacing, params UIElement[] items)
    {
        var p = new StackPanel { Spacing = spacing };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    /// <summary>Card-like group with an optional ⓘ tooltip next to the title and optional right-aligned header control.</summary>
    public static Border Group(string title, UIElement content, string? tip = null, UIElement? headerRight = null)
    {
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = headerRight is null ? new Thickness(0, 0, 0, 2) : new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        header.Children.Add(Label(title, 0, true));
        if (!string.IsNullOrEmpty(tip)) header.Children.Add(Info(tip!));

        var panel = new StackPanel { Spacing = 4 };
        if (headerRight is null)
        {
            panel.Children.Add(header);
        }
        else
        {
            var headerRow = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 4) };
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = Star() });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = Auto() });
            if (headerRight is FrameworkElement fe)
            {
                fe.VerticalAlignment = VerticalAlignment.Center;
                fe.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(fe, 1);
            }
            Grid.SetColumn(header, 0);
            headerRow.Children.Add(header);
            headerRow.Children.Add(headerRight);
            panel.Children.Add(headerRow);
        }
        panel.Children.Add(content);

        return new Border
        {
            Background = S.GroupBg,
            BorderBrush = S.GroupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 8),
            Margin = new Thickness(0, 6, 0, 0),
            Child = panel,
        };
    }

    public static ScrollViewer Page(params UIElement[] children)
    {
        var panel = new StackPanel
        {
            Spacing = 2,
            Padding = new Thickness(12, 8, 12, 10),
        };
        foreach (var c in children) panel.Children.Add(c);

        return new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = S.PageBg,
        };
    }

    public static ListView List(double height = 200)
    {
        return new ListView
        {
            Height = height,
            Background = S.ListBg,
            BorderBrush = S.GroupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            SelectionMode = ListViewSelectionMode.Single,
            AllowDrop = true,
            CanReorderItems = false,
            Padding = new Thickness(0, 2, 0, 2),
        };
    }

    public static async void ShowError(string message) => await ShowDialog("提示", message);

    public static async Task ShowDialog(string title, string message)
    {
        if (App.Window?.Content is not FrameworkElement root || root.XamlRoot is null) return;
        var dlg = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "确定",
            XamlRoot = root.XamlRoot,
        };
        try { await dlg.ShowAsync(); } catch { }
    }

    public static bool WarnIfInvalid(string value, string what)
    {
        if (!string.IsNullOrWhiteSpace(value)) return false;
        ShowError("请选择" + what);
        return true;
    }

    /// <summary>Accepts files dragged from Explorer onto the given element.</summary>
    public static void AttachFileDrop(UIElement target, Action<IReadOnlyList<string>> onFiles)
    {
        target.AllowDrop = true;
        target.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                if (e.DragUIOverride != null) e.DragUIOverride.Caption = "拖放以添加";
            }
        };
        target.Drop += async (_, e) =>
        {
            try
            {
                if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
                // Must be set before any await: after awaiting, the routed event has already
                // continued bubbling and a page-level drop handler would also see these files.
                e.Handled = true;
                var items = await e.DataView.GetStorageItemsAsync();
                var files = new List<string>();
                foreach (var item in items)
                    if (item is Windows.Storage.StorageFile f && !string.IsNullOrEmpty(f.Path)) files.Add(f.Path);
                if (files.Count > 0) onFiles(files);
            }
            catch { }
        };
    }
}

/// <summary>TextBox + browse button, the layout used all over the original tool.</summary>
public sealed class PathRow : Grid
{
    public TextBox Box { get; }
    public Button Button { get; }

    public PathRow(string buttonText = "浏览", double buttonWidth = S.BtnW)
    {
        ColumnSpacing = 6;
        Margin = new Thickness(0, 2, 0, 2);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Box = Ui.Text();
        Button = Ui.Btn(buttonText, buttonWidth);
        SetColumn(Box, 0);
        SetColumn(Button, 1);
        Children.Add(Box);
        Children.Add(Button);
    }

    public string Text
    {
        get => Box.Text;
        set => Box.Text = value;
    }
}