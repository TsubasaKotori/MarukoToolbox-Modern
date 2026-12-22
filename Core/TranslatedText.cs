using System;
using Microsoft.UI.Xaml.Data;

namespace MarukoToolbox.Core;

/// <summary>
/// Lets a ComboBox keep its items in the authored (Chinese) form — pages compare SelectedItem
/// against those literals — while the drop-down and the selection box show the translated text.
/// </summary>
public sealed class TranslatedText : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is string s ? L.T(s) : value;

    public object ConvertBack(object value, Type targetType, object parameter, string language) => value;
}
