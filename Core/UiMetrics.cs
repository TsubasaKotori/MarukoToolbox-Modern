using System;
using System.Collections.Generic;

namespace MarukoToolbox.Core;

/// <summary>
/// Pure-math text width estimation and uniform column sizing helpers (free of UI types so unit tests
/// can verify bilingual layout bounds directly). When text fits inside the baseline <c>minWidth</c>,
/// that baseline is returned unchanged; when localized text (e.g. English) is longer, the width expands
/// to a 4px grid step capped at <c>maxWidth</c> so sibling controls stay aligned and uniform.
/// </summary>
public static class UiMetrics
{
    public const double DefaultFontSize = 13.0;
    public const double HintFontSize = 12.0;
    public const double LabelPadding = 8.0;
    public const double ComboChrome = 58.0;
    public const double CheckBoxChrome = 32.0;
    public const double ButtonChrome = 24.0;
    public const double GridStep = 4.0;

    public static double EstimateTextWidth(string? text, double fontSize = DefaultFontSize, bool bold = false)
    {
        if (string.IsNullOrEmpty(text)) return 0;

        double units = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch >= '\u2E80')
            {
                units += 1.00;
            }
            else if (ch is 'i' or 'l' or 'I' or 'j' or '!' or '|' or '.' or ',' or ':' or ';' or '\'')
            {
                units += 0.28;
            }
            else if (ch is 'f' or 'r' or 't' or ' ' or '(' or ')' or '[' or ']' or '/' or '\\' or '-')
            {
                units += 0.38;
            }
            else if (ch is 'm' or 'w')
            {
                units += 0.88;
            }
            else if (ch is 'W' or 'M' or '@' or '%' or '×' or '—' or '…')
            {
                units += 0.92;
            }
            else if (ch is >= 'A' and <= 'Z')
            {
                units += 0.70;
            }
            else
            {
                units += 0.58;
            }
        }

        return units * fontSize * (bold ? 1.05 : 1.0);
    }

    public static double SnapAndClamp(double width, double minWidth, double maxWidth = double.PositiveInfinity)
    {
        if (double.IsNaN(width) || width <= minWidth)
            return minWidth;

        bool hasCap = !double.IsInfinity(maxWidth) && !double.IsNaN(maxWidth) && maxWidth >= minWidth;
        double val = hasCap ? Math.Min(width, maxWidth) : width;
        double snapped = Math.Ceiling(val / GridStep) * GridStep;
        return hasCap ? Math.Min(snapped, maxWidth) : snapped;
    }

    public static double UniformWidth(
        IEnumerable<string> localizedTexts,
        double chrome,
        double minWidth,
        double maxWidth = double.PositiveInfinity,
        double fontSize = DefaultFontSize,
        bool bold = false,
        Func<string, double>? measureOverride = null)
    {
        double maxText = 0;
        foreach (var text in localizedTexts)
        {
            if (string.IsNullOrEmpty(text)) continue;
            double est = EstimateTextWidth(text, fontSize, bold);
            double measured = measureOverride?.Invoke(text) ?? 0;
            if (double.IsNaN(measured) || double.IsInfinity(measured) || measured < 0) measured = 0;
            double w = Math.Max(est, measured);
            if (w > maxText) maxText = w;
        }
        return SnapAndClamp(maxText + chrome, minWidth, maxWidth);
    }

    private static IEnumerable<string> TranslateAll(IEnumerable<string> texts)
    {
        foreach (var t in texts)
            yield return L.T(t);
    }

    public static double LabelColumnWidth(
        IEnumerable<string> labels,
        double minWidth,
        double maxWidth = 160,
        double fontSize = DefaultFontSize,
        bool bold = false,
        Func<string, double>? measureOverride = null) =>
        UniformWidth(TranslateAll(labels), LabelPadding, minWidth, maxWidth, fontSize, bold, measureOverride);

    public static double ComboColumnWidth(
        IEnumerable<string> items,
        double minWidth,
        double maxWidth = 340,
        double fontSize = DefaultFontSize,
        Func<string, double>? measureOverride = null) =>
        UniformWidth(TranslateAll(items), ComboChrome, minWidth, maxWidth, fontSize, false, measureOverride);

    public static double CheckBoxColumnWidth(
        IEnumerable<string> labels,
        double minWidth,
        double maxWidth = 260,
        double fontSize = DefaultFontSize,
        Func<string, double>? measureOverride = null) =>
        UniformWidth(TranslateAll(labels), CheckBoxChrome, minWidth, maxWidth, fontSize, false, measureOverride);

    public static double ButtonColumnWidth(
        IEnumerable<string> labels,
        double minWidth,
        double maxWidth = 220,
        double fontSize = DefaultFontSize,
        Func<string, double>? measureOverride = null) =>
        UniformWidth(TranslateAll(labels), ButtonChrome, minWidth, maxWidth, fontSize, false, measureOverride);
}
