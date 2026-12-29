using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MarukoToolbox.Core;

/// <summary>
/// One labelled-field row. On wide windows it lays out like the classic single-line grid (fixed label
/// columns, auto-width buttons, one star column that fills the rest). On narrow windows the row reflows
/// its logical groups (a label together with its control) onto additional lines and lets the star column
/// of each line fill the remaining width, so labels never collapse into vertical text and controls are
/// never pushed past the edge of the card.
/// </summary>
public sealed class AdaptiveRow : Panel
{
    private sealed class Cell
    {
        public FrameworkElement Element = null!;
        public GridLength Width;
        public bool IsGap;
        public double Natural;
        public double Nominal;
        public double MeasuredWidth;
    }

    private readonly List<Cell> _cells = new();
    private readonly List<AdaptiveToken> _tokens = new();
    private readonly double _spacing;
    private List<AdaptiveLine> _lines = new();
    private AdaptiveCellSpec[] _specs = Array.Empty<AdaptiveCellSpec>();
    private double _lastPackWidth = -1;
    private double _lastInvalidatedWidth = -1;

    public AdaptiveRow(double spacing, params (GridLength w, FrameworkElement c)[] cells)
    {
        _spacing = spacing;
        Margin = new Thickness(0, 2, 0, 2);
        foreach (var (w, c) in cells)
        {
            _cells.Add(new Cell { Element = c, Width = w, IsGap = c is Border { Child: null } });
            Children.Add(c);
        }
        BuildTokens();
        LinkAccessibilityLabels();
        _specs = new AdaptiveCellSpec[_cells.Count];
    }

    private void LinkAccessibilityLabels()
    {
        for (int i = 0; i + 1 < _cells.Count; i++)
        {
            if (_cells[i].Element is not TextBlock label || _cells[i].Width.IsStar) continue;
            // Skip trailing unit suffixes (an Auto TextBlock immediately following an input control).
            if (_cells[i].Width.IsAuto && i > 0 && !_cells[i - 1].IsGap && _cells[i - 1].Element is not TextBlock)
                continue;

            int nextIdx = i + 1;
            // Look past an optional inline Info icon (ⓘ) between a label and its control.
            if (nextIdx < _cells.Count && _cells[nextIdx].Element is IconElement) nextIdx++;
            if (nextIdx >= _cells.Count) continue;

            var nextEl = _cells[nextIdx].Element;
            if (nextEl is Border { Child: null }) continue;

            static DependencyObject? ResolveControl(FrameworkElement el) => el switch
            {
                PathRow pr => pr.Box,
                TextBox or ComboBox or CheckBox or RadioButton or Slider or NumBox or ToggleSwitch or Button => el,
                Panel p => FindFirstInput(p),
                _ => null,
            };

            var target = ResolveControl(nextEl);
            if (target != null)
            {
                if (Microsoft.UI.Xaml.Automation.AutomationProperties.GetLabeledBy(target) is null &&
                    string.IsNullOrEmpty(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(target)))
                {
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(target, label);
                }
            }
        }
    }

    private static DependencyObject? FindFirstInput(Panel panel)
    {
        foreach (var child in panel.Children)
        {
            if (child is PathRow pr) return pr.Box;
            if (child is TextBox or ComboBox or CheckBox or RadioButton or Slider or NumBox or ToggleSwitch or Button)
                return child;
            if (child is Panel nested && FindFirstInput(nested) is { } found)
                return found;
        }
        return null;
    }

    private void BuildTokens()
    {
        var unit = new List<int>();

        void FlushUnit()
        {
            if (unit.Count == 0) return;
            _tokens.Add(new AdaptiveToken { Cells = unit.ToArray() });
            unit.Clear();
        }

        for (int i = 0; i < _cells.Count; i++)
        {
            var cell = _cells[i];
            if (cell.IsGap)
            {
                FlushUnit();
                _tokens.Add(new AdaptiveToken { IsGap = true, Cells = new[] { i } });
                continue;
            }

            bool opener = IsOpener(i);

            // A trailing Auto-width text such as the "kbps" unit after a number box belongs to the
            // field before it instead of starting a unit of its own.
            if (!opener && unit.Count == 0 && cell.Element is TextBlock && cell.Width.IsAuto &&
                _tokens.Count > 0 && !_tokens[^1].IsGap)
            {
                var last = _tokens[^1];
                var merged = new int[last.Cells.Length + 1];
                last.Cells.CopyTo(merged, 0);
                merged[^1] = i;
                _tokens[^1] = new AdaptiveToken { Cells = merged };
                continue;
            }

            unit.Add(i);
            if (!opener) FlushUnit();
        }
        FlushUnit();
    }

    /// <summary>True when the cell at <paramref name="i"/> is a label / indicator that must stay with the next cell.</summary>
    private bool IsOpener(int i)
    {
        var cell = _cells[i];
        if (cell.Width.IsStar) return false;
        if (cell.Element is IconElement) return true;
        if (cell.Element is TextBlock)
        {
            if (cell.Width.IsAbsolute) return true;
            if (i + 1 >= _cells.Count || _cells[i + 1].IsGap) return false;
            // Unit suffixes such as "px" or "kbps" immediately after an input control belong to that
            // control rather than opening the next field group.
            bool afterInput = i > 0 && !_cells[i - 1].IsGap &&
                _cells[i - 1].Element is (NumBox or TextBox or ComboBox or Slider or PathRow);
            return !afterInput;
        }
        return false;
    }

    private static double StarNominal(FrameworkElement element, double natural)
    {
        switch (element)
        {
            case TextBlock tb:
                // Ellipsis text may shrink freely; plain text asks for its wording (bounded).
                return tb.TextTrimming != TextTrimming.None ? 0 : Math.Min(natural, 400);
            case Slider:
                return 0;
            case PathRow:
                return Math.Min(natural, 180);
            case ComboBox or TextBox:
                return Math.Min(natural, 120);
            default:
                return natural;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int n = _cells.Count;
        if (n == 0) return new Size(0, 0);

        double sumNominal = 0;
        int visibleCount = 0;
        for (int i = 0; i < n; i++)
        {
            var cell = _cells[i];
            bool collapsed = cell.Element.Visibility == Visibility.Collapsed;
            if (collapsed)
            {
                cell.Natural = 0;
                cell.MeasuredWidth = 0;
                cell.Nominal = 0;
            }
            else if (cell.IsGap)
            {
                cell.Natural = 0;
                cell.MeasuredWidth = 0;
                cell.Nominal = cell.Width.IsAbsolute ? cell.Width.Value : 0;
                visibleCount++;
            }
            else if (cell.Width.IsAbsolute)
            {
                double px = Math.Max(0, cell.Width.Value);
                cell.Element.Measure(new Size(px, double.PositiveInfinity));
                cell.Natural = px;
                cell.MeasuredWidth = px;
                cell.Nominal = px;
                visibleCount++;
            }
            else
            {
                cell.Element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double natural = cell.Element.DesiredSize.Width;
                if (double.IsNaN(natural) || double.IsInfinity(natural) || natural < 0) natural = 0;
                cell.Natural = natural;
                cell.MeasuredWidth = natural;
                cell.Nominal = cell.Width.IsAuto ? natural : StarNominal(cell.Element, natural);
                visibleCount++;
            }
            sumNominal += cell.Nominal;

            var kind = cell.Width.IsAbsolute ? AdaptiveCellKind.Pixel
                : cell.Width.IsAuto ? AdaptiveCellKind.Auto
                : AdaptiveCellKind.Star;
            _specs[i] = new AdaptiveCellSpec(kind, cell.Width.Value, cell.Natural, cell.Nominal, cell.IsGap, collapsed);
        }

        double width = availableSize.Width;
        if (double.IsInfinity(width) || double.IsNaN(width))
            width = sumNominal + _spacing * Math.Max(0, visibleCount - 1);
        width = Math.Max(0, width);

        _lastPackWidth = width;
        _lines = AdaptiveRowLayout.Pack(_specs, _tokens, _spacing, width);

        double y = 0;
        foreach (var line in _lines)
        {
            double lineHeight = 0;
            for (int k = 0; k < line.Cells.Count; k++)
            {
                var cell = _cells[line.Cells[k]];
                if (cell.IsGap) continue;
                var el = cell.Element;
                double targetW = Math.Max(0, line.Widths[k]);
                bool canReuse = Math.Abs(targetW - cell.MeasuredWidth) < 0.5 &&
                                (cell.Width.IsAbsolute || el is not TextBlock tb || tb.TextWrapping == TextWrapping.NoWrap);
                if (!canReuse)
                    el.Measure(new Size(targetW, double.PositiveInfinity));
                lineHeight = Math.Max(lineHeight, el.DesiredSize.Height);
            }
            line.Height = lineHeight;
            y += lineHeight;
        }
        if (_lines.Count > 1) y += _spacing * (_lines.Count - 1);

        return new Size(width, y);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_cells.Count > 0 && Math.Abs(finalSize.Width - _lastPackWidth) > 1.0 && finalSize.Width > 0)
        {
            _lastPackWidth = finalSize.Width;
            _lines = AdaptiveRowLayout.Pack(_specs, _tokens, _spacing, finalSize.Width);
            double totalHeight = 0;
            foreach (var line in _lines)
            {
                double lineHeight = 0;
                for (int k = 0; k < line.Cells.Count; k++)
                {
                    var cell = _cells[line.Cells[k]];
                    if (cell.IsGap) continue;
                    var el = cell.Element;
                    double targetW = Math.Max(0, line.Widths[k]);
                    bool canReuse = Math.Abs(targetW - cell.MeasuredWidth) < 0.5 &&
                                    (cell.Width.IsAbsolute || el is not TextBlock tb || tb.TextWrapping == TextWrapping.NoWrap);
                    if (!canReuse)
                    {
                        el.Measure(new Size(targetW, double.PositiveInfinity));
                        cell.MeasuredWidth = targetW;
                    }
                    lineHeight = Math.Max(lineHeight, el.DesiredSize.Height);
                }
                line.Height = lineHeight;
                totalHeight += lineHeight;
            }
            if (_lines.Count > 1) totalHeight += _spacing * (_lines.Count - 1);

            if (totalHeight > finalSize.Height + 0.5 && Math.Abs(finalSize.Width - _lastInvalidatedWidth) > 0.5)
            {
                _lastInvalidatedWidth = finalSize.Width;
                InvalidateMeasure();
            }
        }

        double y = 0;
        foreach (var line in _lines)
        {
            double x = 0;
            for (int k = 0; k < line.Cells.Count; k++)
            {
                double w = line.Widths[k];
                _cells[line.Cells[k]].Element.Arrange(new Rect(x, y, Math.Max(0, w), line.Height));
                x += w + _spacing;
            }
            y += line.Height + _spacing;
        }
        return finalSize;
    }
}
