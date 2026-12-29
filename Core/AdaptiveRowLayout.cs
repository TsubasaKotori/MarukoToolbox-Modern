using System;
using System.Collections.Generic;

namespace MarukoToolbox.Core;

/// <summary>How the width of one cell in an adaptive row is determined.</summary>
public enum AdaptiveCellKind
{
    /// <summary>Fixed pixel width (label columns, number boxes, buttons).</summary>
    Pixel,
    /// <summary>Natural width of the content (labels outside fixed columns, buttons, check boxes).</summary>
    Auto,
    /// <summary>Shares the space left on its line after the Pixel / Auto cells are placed.</summary>
    Star,
}

/// <summary>Width inputs for one cell of an adaptive row, measured without a width constraint.</summary>
/// <param name="Kind">How the width is determined.</param>
/// <param name="Size">Pixel width for <see cref="AdaptiveCellKind.Pixel"/>, star weight for <see cref="AdaptiveCellKind.Star"/>.</param>
/// <param name="Natural">Desired width of the element measured with infinite width.</param>
/// <param name="Nominal">Width the cell asks for while lines are packed (may be smaller than Natural for controls that can shrink).</param>
/// <param name="IsGap">True for empty placeholder cells that only separate fields.</param>
public readonly record struct AdaptiveCellSpec(
    AdaptiveCellKind Kind,
    double Size,
    double Natural,
    double Nominal,
    bool IsGap = false,
    bool IsCollapsed = false);

/// <summary>
/// One packing token: either a logical unit (for example a label together with its control) that must
/// stay on the same line, or a single gap cell that may be dropped at a line boundary.
/// </summary>
public sealed class AdaptiveToken
{
    public bool IsGap { get; init; }
    public int[] Cells { get; init; } = Array.Empty<int>();
}

/// <summary>One line produced by <see cref="AdaptiveRowLayout.Pack"/>: the cells in order and the width allocated to each.</summary>
public sealed class AdaptiveLine
{
    public List<int> Cells { get; } = new();
    public List<double> Widths { get; } = new();
    public double Height { get; set; }
}

/// <summary>
/// Pure line-breaking and width-allocation logic for <see cref="AdaptiveRow"/>, kept free of UI types so it
/// can be unit tested without a UI thread.
/// Rules: cells are packed in token order and a unit never straddles two lines; gap cells are dropped at
/// line boundaries; Pixel / Auto cells keep their width and Star cells share what is left of their line.
/// </summary>
public static class AdaptiveRowLayout
{
    public const double Tolerance = 0.01;

    public static List<AdaptiveLine> Pack(
        IReadOnlyList<AdaptiveCellSpec> cells,
        IReadOnlyList<AdaptiveToken> tokens,
        double spacing,
        double width)
    {
        var lines = new List<AdaptiveLine>();
        var current = new List<int>();
        double used = 0;

        void Flush()
        {
            // Gaps only separate fields inside one line; never keep them at a line edge.
            while (current.Count > 0 && cells[current[^1]].IsGap) current.RemoveAt(current.Count - 1);
            if (current.Count > 0) lines.Add(Allocate(current, cells, spacing, width));
            current = new List<int>();
            used = 0;
        }

        foreach (var token in tokens)
        {
            if (token.IsGap)
            {
                if (current.Count == 0 || token.Cells.Length == 0) continue;
                int gap = token.Cells[0];
                if (cells[gap].IsCollapsed) continue;
                current.Add(gap);
                used += spacing + cells[gap].Nominal;
                continue;
            }

            List<int>? visibleCells = null;
            for (int t = 0; t < token.Cells.Length; t++)
            {
                int idx = token.Cells[t];
                if (cells[idx].IsCollapsed) continue;
                visibleCells ??= new List<int>(token.Cells.Length);
                visibleCells.Add(idx);
            }
            if (visibleCells == null || visibleCells.Count == 0) continue;

            double unitWidth = spacing * Math.Max(0, visibleCells.Count - 1);
            foreach (int idx in visibleCells) unitWidth += cells[idx].Nominal;

            if (current.Count > 0 && used + spacing + unitWidth > width + Tolerance) Flush();

            if (current.Count == 0)
            {
                current.AddRange(visibleCells);
                used = unitWidth;
            }
            else
            {
                current.AddRange(visibleCells);
                used += spacing + unitWidth;
            }
        }

        Flush();
        return lines;
    }

    private static AdaptiveLine Allocate(List<int> line, IReadOnlyList<AdaptiveCellSpec> cells, double spacing, double width)
    {
        var result = new AdaptiveLine();
        double pixelWidth = 0;
        double autoWidth = 0;
        double starWeight = 0;
        foreach (int idx in line)
        {
            var cell = cells[idx];
            if (cell.Kind == AdaptiveCellKind.Pixel) pixelWidth += cell.Size;
            else if (cell.Kind == AdaptiveCellKind.Star) starWeight += cell.Size;
            else autoWidth += cell.Natural;
        }

        double totalSpacing = spacing * Math.Max(0, line.Count - 1);
        double availableForContent = Math.Max(0, width - totalSpacing);
        double pixelScale = 1.0;
        double autoScale = 1.0;
        if (width > 0 && pixelWidth + autoWidth > availableForContent)
        {
            if (pixelWidth >= availableForContent)
            {
                // Ultra-narrow line: scale Pixel and Auto cells proportionally together so Auto
                // labels/buttons are never collapsed to 0 width while Pixel columns stay bounded.
                double totalFixed = pixelWidth + autoWidth;
                double sharedScale = totalFixed > 0 ? availableForContent / totalFixed : 0;
                pixelScale = sharedScale;
                autoScale = sharedScale;
            }
            else if (autoWidth > 0)
            {
                autoScale = (availableForContent - pixelWidth) / autoWidth;
            }
        }

        double usedPixel = pixelWidth * pixelScale;
        double usedAuto = autoWidth * autoScale;
        double remaining = width - usedPixel - usedAuto - totalSpacing;
        double starSpace = Math.Max(0, remaining);
        foreach (int idx in line)
        {
            var cell = cells[idx];
            double w = cell.Kind switch
            {
                AdaptiveCellKind.Pixel => cell.Size * pixelScale,
                AdaptiveCellKind.Star => starWeight > 0 ? starSpace * cell.Size / starWeight : 0,
                _ => cell.Natural * autoScale,
            };
            result.Cells.Add(idx);
            result.Widths.Add(Math.Max(0, w));
        }
        return result;
    }
}
