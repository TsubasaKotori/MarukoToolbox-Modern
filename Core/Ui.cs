using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace MarukoToolbox.Core;

/// <summary>Shared typography, dimensions, and theme-aware resource lookup helpers.</summary>
public static class S
{
    public static readonly FontFamily UiFont = new("Microsoft YaHei UI");
    public static readonly FontFamily MonoFont = new("Consolas");
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons");
    public static readonly SolidColorBrush PageBg = new(Color.FromArgb(0, 0, 0, 0));
    public static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);

    public const double BtnW = 84;
    public const double LabelW = 70;
    public const double FontSize = 13;

    public static Style? AppStyle(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var v) == true ? v as Style : null;

    /// <summary>No-op compatibility shim: theme resources now update live via App.xaml ThemeResource styles.</summary>
    public static void UseTheme(bool dark) { }
}

public static class Ui
{
    private static readonly SemaphoreSlim DialogGate = new(1, 1);

    public static GridLength Star(double v = 1) => new(v, GridUnitType.Star);
    public static GridLength Auto() => GridLength.Auto;
    public static GridLength Px(double v) => new(v, GridUnitType.Pixel);

    public const double CtlH = 32;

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
        if (width > 0) tb.Width = width;
        return tb;
    }

    /// <summary>Small ⓘ glyph with a tooltip; replaces long inline explanations.</summary>
    public static FontIcon Info(string tip, double size = 13)
    {
        var localized = L.T(tip);
        var icon = new FontIcon
        {
            Glyph = "\uE946",
            FontFamily = S.IconFont,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.65,
            Margin = new Thickness(0, 2, 0, 0),
        };
        ToolTipService.SetToolTip(icon, localized);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(icon, localized);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(icon, localized);
        return icon;
    }

    public static void SetTip(DependencyObject target, string tip) => ToolTipService.SetToolTip(target, L.T(tip));

    /// <summary>Enforces tabular (monospaced) numerals for metrics, durations, bitrates, and table columns.</summary>
    public static T Tabular<T>(T target) where T : DependencyObject
    {
        Typography.SetNumeralAlignment(target, FontNumeralAlignment.Tabular);
        return target;
    }

    public static FontIcon Icon(string glyph, double size = 13, double opacity = 0.82) => new()
    {
        Glyph = glyph,
        FontFamily = S.IconFont,
        FontSize = size,
        Opacity = opacity,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    /// <summary>Monochrome linear icon button using Segoe Fluent Icons (replaces Unicode symbols/emoji).</summary>
    public static Button IconBtn(string glyph, string tooltip, double size = 28, double iconSize = 11)
    {
        var b = new Button
        {
            Content = Icon(glyph, iconSize, 0.8),
            Width = size,
            Height = size,
            MinWidth = size,
            MinHeight = size,
            Padding = new Thickness(0),
            Background = S.TransparentBrush,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(tooltip))
        {
            SetTip(b, tooltip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, L.T(tooltip));
        }
        return b;
    }

    public static TextBlock Hint(string text)
    {
        var tb = new TextBlock
        {
            Text = L.T(text),
            FontFamily = S.UiFont,
            VerticalAlignment = VerticalAlignment.Center,
            Style = S.AppStyle("HintTextStyle"),
        };
        return Tabular(tb);
    }

    /// <summary>Borderless secondary specification readout with tabular numerals.</summary>
    public static TextBlock SpecText(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = S.UiFont,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = S.AppStyle("SpecMetaTextStyle"),
        };
        return Tabular(tb);
    }

    public static Border Badge(string text, bool accent = false)
    {
        var tb = Tabular(new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            FontFamily = S.UiFont,
            FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (accent) tb.Style = S.AppStyle("AccentTextStyle");
        return new Border
        {
            Style = S.AppStyle("BadgeBorderStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb,
        };
    }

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
            FontFamily = string.Equals(font, "Consolas", StringComparison.OrdinalIgnoreCase) ? S.MonoFont : new FontFamily(font),
            Padding = new Thickness(8, 6, 8, 6),
            VerticalAlignment = VerticalAlignment.Top,
        };
    }

    public static Button Btn(string text, double width = S.BtnW)
    {
        var b = new Button
        {
            Content = L.T(text),
            FontSize = S.FontSize,
            FontFamily = S.UiFont,
            Height = CtlH,
            MinHeight = CtlH,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(10, 4, 10, 4),
        };
        // Use MinWidth instead of fixed Width so concise Chinese labels keep a uniform baseline while
        // longer English labels expand cleanly instead of clipping.
        if (!double.IsNaN(width) && width > 0) b.MinWidth = width;
        return b;
    }

    public static Button PrimaryBtn(string text, double width = 120)
    {
        var b = Btn(text, width);
        if (S.AppStyle("AccentButtonStyle") is { } style) b.Style = style;
        return b;
    }

    /// <summary>Primary action button using WinUI 3's AccentButtonStyle so it stands out in both light and dark themes.</summary>
    public static Button AccentBtn(string text, double width = S.BtnW) => PrimaryBtn(text, width);

    /// <summary>
    /// Compact header action used for "Clear" in every card: same height, padding and corner
    /// radius everywhere so the action reads as one consistent control across pages.
    /// </summary>
    public static Button ClearBtn(string text = "清空")
    {
        var b = Btn(text, double.NaN);
        b.MinWidth = 0;
        b.Height = 28;
        b.MinHeight = 28;
        b.Padding = new Thickness(10, 0, 10, 0);
        b.CornerRadius = new CornerRadius(5);
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }

    /// <summary>
    /// Opts a single element into WinUI's built-in <see cref="EntranceThemeTransition"/>: it plays
    /// each time the element appears (for example a panel revealed by a mode switch) and stays
    /// silent when the system "Animation effects" setting is off.
    /// </summary>
    public static T Entrance<T>(T element, double fromVerticalOffset = 16) where T : UIElement
    {
        element.Transitions ??= new TransitionCollection();
        element.Transitions.Add(new EntranceThemeTransition
        {
            FromVerticalOffset = fromVerticalOffset,
            IsStaggeringEnabled = false,
        });
        return element;
    }

    /// <summary>Opts a panel into the same built-in entrance transition for children added later.</summary>
    public static T EntranceChildren<T>(T panel, double fromVerticalOffset = 16) where T : Panel
    {
        panel.ChildrenTransitions ??= new TransitionCollection();
        panel.ChildrenTransitions.Add(new EntranceThemeTransition
        {
            FromVerticalOffset = fromVerticalOffset,
            IsStaggeringEnabled = false,
        });
        return panel;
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

    /// <summary>Creates a styled ComboBox that ignores mouse-wheel selection switching when closed.</summary>
    public static ComboBox CreateCombo() => new NoWheelComboBox
    {
        FontSize = S.FontSize,
        FontFamily = S.UiFont,
        MinWidth = 0,
        Height = CtlH,
        MinHeight = CtlH,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static ComboBox Combo(params string[] items)
    {
        var cb = CreateCombo();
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

    private static Func<string, double> CreateTextMeasurer(double fontSize, bool bold)
    {
        TextBlock? probe = null;
        try
        {
            probe = new TextBlock
            {
                FontFamily = S.UiFont,
                FontSize = fontSize,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.NoWrap,
            };
        }
        catch { }

        return s =>
        {
            if (probe == null || string.IsNullOrEmpty(s)) return 0;
            try
            {
                probe.Text = s;
                probe.InvalidateMeasure();
                probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                var w = probe.DesiredSize.Width;
                return double.IsNaN(w) || double.IsInfinity(w) || w < 0 ? 0 : w;
            }
            catch { return 0; }
        };
    }

    private static List<string> CollectComboTexts(IEnumerable<ComboBox> combos, IEnumerable<string>? extraTexts)
    {
        var list = new List<string>();
        foreach (var cb in combos)
        {
            foreach (var item in cb.Items)
            {
                switch (item)
                {
                    case string s:
                        list.Add(L.T(s));
                        break;
                    case ComboBoxItem cbi when cbi.Content is string c:
                        list.Add(c);
                        break;
                    case ComboBoxItem cbi when cbi.Tag is string tag:
                        list.Add(L.T(tag));
                        break;
                }
            }
        }
        if (extraTexts != null)
        {
            foreach (var t in extraTexts)
                list.Add(L.T(t));
        }
        return list;
    }

    public static double UniformLabelWidth(double minWidth, double maxWidth, double fontSize, bool bold, params string[] labels) =>
        UiMetrics.LabelColumnWidth(labels, minWidth, maxWidth, fontSize, bold, CreateTextMeasurer(fontSize, bold));

    public static double UniformLabelWidth(double minWidth, double maxWidth, IEnumerable<string> labels, double fontSize = S.FontSize, bool bold = false) =>
        UiMetrics.LabelColumnWidth(labels, minWidth, maxWidth, fontSize, bold, CreateTextMeasurer(fontSize, bold));

    public static double UniformLabelWidth(double minWidth, double maxWidth, params string[] labels) =>
        UniformLabelWidth(minWidth, maxWidth, S.FontSize, false, labels);

    public static double UniformLabelWidth(double minWidth, params string[] labels) =>
        UniformLabelWidth(minWidth, 160, S.FontSize, false, labels);

    public static double UniformComboWidth(double minWidth, double maxWidth, IEnumerable<ComboBox> combos, IEnumerable<string>? extraTexts = null)
    {
        var texts = CollectComboTexts(combos, extraTexts);
        return UiMetrics.UniformWidth(texts, UiMetrics.ComboChrome, minWidth, maxWidth, S.FontSize, false, CreateTextMeasurer(S.FontSize, false));
    }

    public static double UniformComboWidth(double minWidth, double maxWidth, params ComboBox[] combos) =>
        UniformComboWidth(minWidth, maxWidth, (IEnumerable<ComboBox>)combos, null);

    public static double UniformComboWidth(double minWidth, params ComboBox[] combos) =>
        UniformComboWidth(minWidth, 340, (IEnumerable<ComboBox>)combos, null);

    public static double UniformCheckBoxWidth(double minWidth, double maxWidth, params string[] labels) =>
        UiMetrics.CheckBoxColumnWidth(labels, minWidth, maxWidth, S.FontSize, CreateTextMeasurer(S.FontSize, false));

    public static double UniformCheckBoxWidth(double minWidth, params string[] labels) =>
        UniformCheckBoxWidth(minWidth, 260, labels);

    public static double UniformButtonWidth(double minWidth, double maxWidth, params string[] labels) =>
        UiMetrics.ButtonColumnWidth(labels, minWidth, maxWidth, S.FontSize, CreateTextMeasurer(S.FontSize, false));

    public static double UniformButtonWidth(double minWidth, params string[] labels) =>
        UniformButtonWidth(minWidth, 220, labels);

    /// <summary>
    /// Creates a labelled-field row: a single line on wide windows, automatically reflowing its
    /// label/control groups onto additional lines when the available width gets small.
    /// </summary>
    public static AdaptiveRow Row(double spacing, params (GridLength w, FrameworkElement c)[] cells)
        => new(spacing, cells);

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

    /// <summary>Clean section header used above flat SettingsCard lists (avoids nested cards).</summary>
    public static StackPanel SectionTitle(string title, string? tip = null)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(2, 4, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(Label(title, 0, true));
        if (!string.IsNullOrEmpty(tip)) row.Children.Add(Info(tip!));
        return row;
    }

    /// <summary>Native Windows 11 card group backed by App.xaml ThemeResource CardBorderStyle.</summary>
    public static Border Group(string title, UIElement content, string? tip = null, FrameworkElement? rightHeader = null)
    {
        var headerGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 6) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = Star() });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        leftHeader.Children.Add(Label(title, 0, true));
        if (!string.IsNullOrEmpty(tip)) leftHeader.Children.Add(Info(tip!));

        Grid.SetColumn(leftHeader, 0);
        headerGrid.Children.Add(leftHeader);
        if (rightHeader != null)
        {
            rightHeader.VerticalAlignment = VerticalAlignment.Center;
            rightHeader.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(rightHeader, 1);
            headerGrid.Children.Add(rightHeader);
        }

        var panel = new StackPanel { Spacing = 6 };
        // Same built-in reposition animation PowerToys uses for its settings cards
        // (SettingsCardsAnimations): children that shift after a layout change glide into place.
        panel.ChildrenTransitions = new TransitionCollection
        {
            new RepositionThemeTransition { IsStaggeringEnabled = false },
        };
        panel.Children.Add(headerGrid);
        panel.Children.Add(content);

        return new Border
        {
            Style = S.AppStyle("CardBorderStyle"),
            Child = panel,
        };
    }

    /// <summary>Windows 11 SettingsCard-style row: monochrome linear icon + title/description on left, control on right.</summary>
    public static Border SettingsCard(string glyph, string title, string description, FrameworkElement control)
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = Px(20) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = Star() });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = Icon(glyph, 16, 0.82);
        var titleLabel = Label(title, 0, true);
        titleLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(titleLabel);
        if (!string.IsNullOrEmpty(description))
            textStack.Children.Add(Hint(description));

        if (Microsoft.UI.Xaml.Automation.AutomationProperties.GetLabeledBy(control) is null &&
            string.IsNullOrEmpty(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(control)))
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(control, titleLabel);
        }

        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(textStack, 1);
        Grid.SetColumn(control, 2);
        g.Children.Add(icon);
        g.Children.Add(textStack);
        g.Children.Add(control);

        return new Border
        {
            Style = S.AppStyle("CardBorderStyle"),
            Padding = new Thickness(16, 12, 16, 12),
            Child = g,
        };
    }

    public static ScrollViewer Page(params UIElement[] children)
    {
        var panel = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(20, 14, 20, 20),
        };
        // Mirrors PowerToys' SettingsCardsAnimations on the settings page content: cards that
        // move after a child is added/removed/resized animate to their new position. The page's
        // own entrance transition comes from MainWindow.Host.ChildrenTransitions.
        panel.ChildrenTransitions = new TransitionCollection
        {
            new RepositionThemeTransition { IsStaggeringEnabled = false },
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
            Style = S.AppStyle("SurfaceListViewStyle"),
            SelectionMode = ListViewSelectionMode.Single,
            AllowDrop = true,
            CanReorderItems = false,
            Padding = new Thickness(0, 2, 0, 2),
        };
    }

    public static void CopyToClipboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            var dp = new DataPackage();
            dp.SetText(text);
            Clipboard.SetContent(dp);
        }
        catch { }
    }

    /// <summary>
    /// Shows any caller-constructed <see cref="ContentDialog"/> serialized through the global <see cref="DialogGate"/>
    /// so overlapping dialogs across windows/pages never throw WinUI's single-dialog exception.
    /// </summary>
    public static async Task<ContentDialogResult> ShowCustomDialogAsync(ContentDialog dialog, Action? beforeShow = null, Action? afterHide = null)
    {
        await DialogGate.WaitAsync();
        try
        {
            beforeShow?.Invoke();
            return await dialog.ShowAsync();
        }
        finally
        {
            afterHide?.Invoke();
            DialogGate.Release();
        }
    }

    private static FrameworkElement? EnsureMainWindowReadyForDialog()
    {
        var win = App.Window;
        if (win?.Content is not FrameworkElement root || root.XamlRoot is null) return null;
        if (!win.AppWindow.IsVisible ||
            (win.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized }))
        {
            win.RestoreFromTray();
        }
        return root;
    }

    public static async void ShowError(string message) => await ShowDialog("提示", message);

    public static async Task ShowDialog(string title, string message)
    {
        if (EnsureMainWindowReadyForDialog() is not FrameworkElement root) return;
        await DialogGate.WaitAsync();
        try
        {
            root = EnsureMainWindowReadyForDialog() ?? root;
            var dlg = new ContentDialog
            {
                Title = L.T(title),
                Content = new TextBlock { Text = L.T(message), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                CloseButtonText = L.T("确定"),
                RequestedTheme = root.RequestedTheme,
                XamlRoot = root.XamlRoot,
            };
            await dlg.ShowAsync();
        }
        catch { }
        finally { DialogGate.Release(); }
    }

    public static async Task<bool> ShowConfirmAsync(string title, string message, string primaryText = "确定", string closeText = "取消")
    {
        if (EnsureMainWindowReadyForDialog() is not FrameworkElement root) return false;
        await DialogGate.WaitAsync();
        try
        {
            root = EnsureMainWindowReadyForDialog() ?? root;
            var dlg = new ContentDialog
            {
                Title = L.T(title),
                Content = new TextBlock { Text = L.T(message), TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = L.T(primaryText),
                CloseButtonText = L.T(closeText),
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = root.RequestedTheme,
                XamlRoot = root.XamlRoot,
            };
            return await dlg.ShowAsync() == ContentDialogResult.Primary;
        }
        catch { return false; }
        finally { DialogGate.Release(); }
    }

    public static async Task<string?> ShowPromptAsync(string title, string placeholder, string defaultValue = "")
    {
        if (EnsureMainWindowReadyForDialog() is not FrameworkElement root) return null;
        await DialogGate.WaitAsync();
        try
        {
            root = EnsureMainWindowReadyForDialog() ?? root;
            var box = Text(defaultValue);
            box.PlaceholderText = L.T(placeholder);
            var dlg = new ContentDialog
            {
                Title = L.T(title),
                Content = box,
                PrimaryButtonText = L.T("确定"),
                CloseButtonText = L.T("取消"),
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = root.RequestedTheme,
                XamlRoot = root.XamlRoot,
            };
            var res = await dlg.ShowAsync();
            return res == ContentDialogResult.Primary ? box.Text.Trim() : null;
        }
        catch { return null; }
        finally { DialogGate.Release(); }
    }

    public static bool WarnIfInvalid(string value, string what)
    {
        if (!string.IsNullOrWhiteSpace(value)) return false;
        ShowError(L.F("请选择{0}", "Please select {0}", L.T(what)));
        return true;
    }

    /// <summary>Verifies FFmpeg is available before enqueuing a job; shows a clear guidance dialog if missing.</summary>
    public static bool CheckFfmpegAvailable()
    {
        if (Tools.HasFfmpeg) return true;
        ShowError(L.T("未找到 ffmpeg，请在设置 → 组件中心下载或指定路径。"));
        return false;
    }

    /// <summary>
    /// Prompts the user when the chosen output format/container does not match the output file extension:
    /// Primary = output using the file extension's format; Secondary = keep selected format and rewrite extension; Close = cancel.
    /// </summary>
    public static async Task<(bool Proceed, string ChosenFormat, string ChosenOutputPath)> ResolveFormatExtensionMismatchAsync(
        string selectedFormat,
        string expectedDefaultExt,
        string currentOutputPath,
        IReadOnlyList<string> supportedFormats,
        string defaultSourceFile,
        string defaultSuffix,
        IReadOnlyList<string>? inputFilesToAvoid = null,
        bool isAudioEncoder = false)
    {
        if (Cmd.IsExtensionMatchingFormat(selectedFormat, currentOutputPath, isAudioEncoder))
            return (true, selectedFormat, currentOutputPath);

        if (EnsureMainWindowReadyForDialog() is not FrameworkElement root)
            return (false, selectedFormat, currentOutputPath);

        var rawExt = System.IO.Path.GetExtension(currentOutputPath);
        var extNoDot = rawExt.TrimStart('.').ToLowerInvariant();
        var matchedExtOption = Cmd.MatchFormatOptionForExtension(extNoDot, supportedFormats, isAudioEncoder);

        string selectedDisplay = selectedFormat.Trim().ToUpperInvariant();
        string extOptionDisplay = (matchedExtOption ?? extNoDot).Trim().ToUpperInvariant();

        string RewrittenPath()
        {
            var ext = expectedDefaultExt.StartsWith('.') ? expectedDefaultExt : "." + expectedDefaultExt;
            var changed = Cmd.ChangeExt(currentOutputPath, ext);
            var reserved = TaskQueue.Current.GetReservedOutputPaths();
            var avoid = inputFilesToAvoid ?? new[] { defaultSourceFile };
            foreach (var raw in avoid)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                try
                {
                    var fullAvoid = System.IO.Path.GetFullPath(raw);
                    reserved.Add(fullAvoid);
                    if (string.Equals(System.IO.Path.GetFullPath(changed), fullAvoid, StringComparison.OrdinalIgnoreCase))
                    {
                        var dir = System.IO.Path.GetDirectoryName(changed) ?? "";
                        return Cmd.OutputIn(defaultSourceFile, defaultSuffix, ext, dir, reserved);
                    }
                }
                catch { }
            }
            try
            {
                var fullChanged = System.IO.Path.GetFullPath(changed);
                if (reserved.Contains(fullChanged))
                    return Cmd.UniquePath(fullChanged, reserved);
            }
            catch { }
            return changed;
        }

        var dlg = new ContentDialog
        {
            Title = L.T("输出格式与文件后缀不一致"),
            Content = new TextBlock
            {
                Text = L.F(
                    "当前输出格式设置为{0}，但输出文件名以.{1}结尾，直接输出会导致文件损坏或无法播放。请选择处理方式：",
                    "The output format is set to {0}, but the output filename ends with .{1}. Proceeding directly may produce a corrupted or unplayable file. How would you like to proceed?",
                    selectedDisplay,
                    extNoDot),
                TextWrapping = TextWrapping.Wrap,
            },
            CloseButtonText = L.T("取消"),
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = root.RequestedTheme,
            XamlRoot = root.XamlRoot,
        };

        if (matchedExtOption != null)
        {
            dlg.PrimaryButtonText = L.F("输出为{0}", "Output as {0}", extOptionDisplay);
            dlg.SecondaryButtonText = L.F("输出为{0}", "Output as {0}", selectedDisplay);
            var res = await ShowCustomDialogAsync(dlg, beforeShow: () => EnsureMainWindowReadyForDialog());
            return res switch
            {
                ContentDialogResult.Primary => (true, matchedExtOption, currentOutputPath),
                ContentDialogResult.Secondary => (true, selectedFormat, RewrittenPath()),
                _ => (false, selectedFormat, currentOutputPath),
            };
        }
        else
        {
            dlg.PrimaryButtonText = L.F("输出为{0}", "Output as {0}", selectedDisplay);
            var res = await ShowCustomDialogAsync(dlg, beforeShow: () => EnsureMainWindowReadyForDialog());
            return res == ContentDialogResult.Primary
                ? (true, selectedFormat, RewrittenPath())
                : (false, selectedFormat, currentOutputPath);
        }
    }

    public static void ShowOutputPathError(OutputPathResolution res, string outputLabel = "输出")
    {
        switch (res.Error)
        {
            case OutputPathError.Empty:
                ShowError(L.F("请选择{0}", "Please select {0}", L.T(outputLabel)));
                break;
            case OutputPathError.DirectoryNotFound:
                ShowError(L.F("输出目录不存在：{0}", "Output folder does not exist: {0}", res.ErrorDetail ?? ""));
                break;
            case OutputPathError.SameAsInput:
                ShowError("输出文件不能与输入文件相同");
                break;
            default:
                ShowError("输出路径无效，请检查文件名或目录。");
                break;
        }
    }

    internal static bool IsExplicitFileOutputText(string? rawText)
    {
        var norm = Cmd.NormalizePath(rawText);
        return !string.IsNullOrEmpty(norm) &&
               !norm.EndsWith('\\') &&
               !norm.EndsWith('/') &&
               !System.IO.Directory.Exists(norm);
    }

    /// <summary>Validates an optional batch output directory. Empty means source directory and is allowed.</summary>
    public static bool ValidateOutputDirectory(string? outputDir, out string normalizedDir)
    {
        normalizedDir = Cmd.NormalizePath(outputDir);
        if (string.IsNullOrEmpty(normalizedDir)) return true;
        var res = Cmd.ValidateOutputDirectory(normalizedDir);
        if (!res.Ok)
        {
            ShowOutputPathError(res, "输出目录");
            return false;
        }
        normalizedDir = res.Path;
        return true;
    }

    /// <summary>
    /// Validates input/output paths, defaulting blank output to the source file's directory with
    /// <paramref name="defaultSuffix"/> and <paramref name="defaultExt"/>, and failing if the output directory does not exist.
    /// </summary>
    public static bool TryResolveAndValidateIoPaths(
        string? input,
        string? output,
        string defaultSuffix,
        string defaultExt,
        out string resolvedInput,
        out string resolvedOutput,
        string inputLabel = "输入",
        string outputLabel = "输出",
        bool requireInputExists = true)
    {
        resolvedInput = Cmd.NormalizePath(input);
        resolvedOutput = "";
        if (WarnIfInvalid(resolvedInput, inputLabel)) return false;
        if (requireInputExists && !System.IO.File.Exists(resolvedInput))
        {
            ShowError(L.F("文件不存在：{0}", "File not found: {0}", resolvedInput));
            return false;
        }

        var res = Cmd.ResolveOutputFile(output, resolvedInput, defaultSuffix, defaultExt, new[] { resolvedInput },
            TaskQueue.Current.GetReservedOutputPaths());
        if (!res.Ok)
        {
            ShowOutputPathError(res, outputLabel);
            return false;
        }
        resolvedOutput = res.Path;
        return true;
    }

    /// <summary>Validates input/output paths: non-empty, input file exists, output directory exists, and output differs from input.</summary>
    public static bool ValidateIoPaths(string input, string output, string inputLabel = "输入", string outputLabel = "输出", bool requireInputExists = true)
    {
        var normIn = Cmd.NormalizePath(input);
        if (WarnIfInvalid(normIn, inputLabel)) return false;
        if (requireInputExists && !System.IO.File.Exists(normIn))
        {
            ShowError(L.F("文件不存在：{0}", "File not found: {0}", normIn));
            return false;
        }
        var res = Cmd.ResolveOutputFile(output, defaultSourceFile: null, "", "", new[] { normIn });
        if (!res.Ok)
        {
            ShowOutputPathError(res, outputLabel);
            return false;
        }
        return true;
    }

    private sealed class ButtonFlashState
    {
        public string OriginalText = "";
        public Guid Token;
    }

    private static readonly ConditionalWeakTable<Button, ButtonFlashState> _flashStates = new();

    /// <summary>Briefly flashes feedback text (e.g. "已复制") on a button without losing its original label on rapid clicks.</summary>
    public static async void FlashButtonText(Button btn, string tempText, int durationMs = 1400)
    {
        try
        {
            var state = _flashStates.GetValue(btn, b => new ButtonFlashState { OriginalText = b.Content as string ?? "" });
            var token = Guid.NewGuid();
            state.Token = token;
            btn.Content = L.T(tempText);
            await Task.Delay(durationMs);
            if (_flashStates.TryGetValue(btn, out var cur) && cur.Token == token)
            {
                _flashStates.Remove(btn);
                btn.Content = cur.OriginalText;
            }
        }
        catch { }
    }

    /// <summary>Accepts files dragged from Explorer onto the given element.</summary>
    public static void AttachFileDrop(UIElement target, Action<IReadOnlyList<string>> onFiles, string caption = "拖放以添加")
    {
        target.AllowDrop = true;
        target.DragOver += (_, e) => HandleStorageDragOver(e, caption);
        target.Drop += (_, e) => HandleStorageDrop(target, e, onFiles);
    }

    /// <summary>
    /// Accepts files dragged directly onto a PathRow (including inside its TextBox, where WinUI 3 normally
    /// marks DragOver/Drop as handled and swallows regular += handlers).
    /// </summary>
    public static void AttachPathRowFileDrop(PathRow row, Action<IReadOnlyList<string>> onFiles, string caption = "拖放以添加")
    {
        row.Box.AllowDrop = true;
        row.Box.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, e) => HandleStorageDragOver(e, caption)), true);
        row.Box.AddHandler(UIElement.DropEvent, new DragEventHandler((_, e) => HandleStorageDrop(row, e, onFiles)), true);
        AttachFileDrop(row, onFiles, caption);
    }

    private static void HandleStorageDragOver(DragEventArgs e, string caption)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.Copy;
        if (e.DragUIOverride != null) e.DragUIOverride.Caption = L.T(caption);
    }

    private static async void HandleStorageDrop(UIElement target, DragEventArgs e, Action<IReadOnlyList<string>> onFiles)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var directFiles = new List<string>();
            var folders = new List<string>();
            foreach (var item in items)
            {
                if (item is Windows.Storage.StorageFile f && !string.IsNullOrEmpty(f.Path))
                    directFiles.Add(f.Path);
                else if (item is Windows.Storage.StorageFolder dir && !string.IsNullOrEmpty(dir.Path))
                    folders.Add(dir.Path);
            }

            if (folders.Count > 0)
            {
                var expanded = await Task.Run(() => ExpandDroppedFolders(folders, maxFiles: 500, maxDepth: 3));
                directFiles.AddRange(expanded);
            }

            if (target is FrameworkElement fe && !fe.IsLoaded) return;
            if (directFiles.Count > 0) onFiles(directFiles);
        }
        catch { }
        finally
        {
            deferral.Complete();
        }
    }

    private static List<string> ExpandDroppedFolders(IReadOnlyList<string> folders, int maxFiles, int maxDepth)
    {
        var results = new List<string>();
        void Walk(string dir, int depth)
        {
            if (results.Count >= maxFiles || depth > maxDepth) return;
            try
            {
                var files = System.IO.Directory.GetFiles(dir);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (var f in files)
                {
                    results.Add(f);
                    if (results.Count >= maxFiles) return;
                }
                if (depth < maxDepth)
                {
                    var subDirs = System.IO.Directory.GetDirectories(dir);
                    Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
                    foreach (var sd in subDirs)
                    {
                        Walk(sd, depth + 1);
                        if (results.Count >= maxFiles) return;
                    }
                }
            }
            catch { }
        }

        foreach (var folder in folders) Walk(folder, 0);
        return results;
    }
}

/// <summary>TextBox + browse button, the classic MarukoToolbox input row.</summary>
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
        if (!string.IsNullOrWhiteSpace(buttonText))
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Box, L.T(buttonText));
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

/// <summary>
/// A ComboBox that ignores mouse-wheel input while closed so scrolling the page
/// (or accidentally bumping the wheel after selecting an option) never switches selection.
/// </summary>
public sealed class NoWheelComboBox : ComboBox
{
    protected override void OnPointerWheelChanged(PointerRoutedEventArgs e)
    {
        if (IsDropDownOpen)
        {
            base.OnPointerWheelChanged(e);
            return;
        }

        // Intentionally skip base.OnPointerWheelChanged(e) without marking e.Handled = true:
        // prevents WinUI 3's closed-ComboBox wheel selection cycling while allowing the event
        // to bubble up to the parent ScrollViewer for normal page scrolling.
    }
}
