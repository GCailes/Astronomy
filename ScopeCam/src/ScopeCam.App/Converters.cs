using System.Globalization;
using System.Windows;
using System.Windows.Data;
using ScopeCam.Core;

namespace ScopeCam.App;

/// <summary>
/// The width of a camera's column for the layout: a share of the space when the layout shows that camera, else
/// none. The parameter is the camera (<c>Finder</c> or <c>Eyepiece</c>).
/// </summary>
public sealed class LayoutToColumnWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is ViewLayout layout && Enum.TryParse<ScopeCamera>(parameter?.ToString(), out var camera) && layout.Shows(camera)
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Visible when the layout shows the camera named by the parameter.</summary>
public sealed class LayoutToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is ViewLayout layout && Enum.TryParse<ScopeCamera>(parameter?.ToString(), out var camera) && layout.Shows(camera)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
