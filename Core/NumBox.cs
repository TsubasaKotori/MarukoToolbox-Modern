using System;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace MarukoToolbox.Core;

/// <summary>
/// A plain numeric TextBox: no spin buttons, no clear ("×") affordance - just a typed number.
/// Only characters that can form a valid number are accepted, and the value is clamped to
/// <see cref="Minimum"/>..<see cref="Maximum"/> while typing and again when focus leaves.
/// </summary>
public sealed class NumBox : TextBox
{
    private double _value;
    private double _step = 1;

    public NumBox(double value, double step = 1)
    {
        FontSize = S.FontSize;
        FontFamily = S.UiFont;
        Typography.SetNumeralAlignment(this, FontNumeralAlignment.Tabular);
        Width = 116;
        Height = Ui.CtlH;
        MinHeight = Ui.CtlH;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        Padding = new Thickness(8, 4, 8, 4);
        _step = step;
        _value = value;
        Text = Format(value);

        BeforeTextChanging += (_, e) => e.Cancel = !IsAccepted(e.NewText);
        TextChanged += (_, _) => Parse();
        LostFocus += (_, _) =>
        {
            Clamp();
            Text = Format(_value);
        };
    }

    public double Minimum { get; set; }

    public double Maximum { get; set; } = 100000;

    public double Step
    {
        get => _step;
        set
        {
            if (Math.Abs(_step - value) < 1e-9) return;
            _step = value;
            Text = Format(_value);
        }
    }

    public event EventHandler? ValueChanged;

    public double Value
    {
        get => _value;
        set
        {
            var v = Math.Clamp(value, Minimum, Maximum);
            var changed = Math.Abs(_value - v) > 1e-9;
            _value = v;
            Text = Format(v);
            if (changed) ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>True when the typed text can still become a number (digits, one dot, optional leading minus).</summary>
    private bool IsAccepted(string? text)
    {
        if (string.IsNullOrEmpty(text)) return true;
        var decimals = Step < 1;
        var negatives = Minimum < 0;
        var dotSeen = false;
        for (int i = 0; i < text!.Length; i++)
        {
            var ch = text[i];
            if (char.IsAsciiDigit(ch)) continue;
            if (ch == '-' && negatives && i == 0) continue;
            if ((ch == '.' || ch == ',') && decimals && !dotSeen)
            {
                dotSeen = true;
                continue;
            }
            return false;
        }
        return true;
    }

    private string Format(double v) =>
        Step >= 1 ? Math.Round(v).ToString(CultureInfo.InvariantCulture)
                  : v.ToString("0.###", CultureInfo.InvariantCulture);

    private void Parse()
    {
        var text = (Text ?? "").Replace(',', '.');
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return;
        v = Math.Clamp(v, Minimum, Maximum);
        if (Math.Abs(v - _value) < 1e-9) return;
        _value = v;
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Clamp()
    {
        var v = Math.Clamp(_value, Minimum, Maximum);
        if (Math.Abs(v - _value) < 1e-9) return;
        _value = v;
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }
}
