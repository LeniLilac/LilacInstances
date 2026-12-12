using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace LilacInstances.App;

/// <summary>Attached properties the shared button template reads.</summary>
public static class Ui
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.RegisterAttached(
        "CornerRadius", typeof(CornerRadius), typeof(Ui), new FrameworkPropertyMetadata(new CornerRadius(9)));

    /// <summary>The colour washed over a button on hover (white on dark fills, black on light ones).</summary>
    public static readonly DependencyProperty WashProperty = DependencyProperty.RegisterAttached(
        "Wash", typeof(Brush), typeof(Ui), new FrameworkPropertyMetadata(Brushes.White));

    public static CornerRadius GetCornerRadius(DependencyObject element) => (CornerRadius)element.GetValue(CornerRadiusProperty);
    public static void SetCornerRadius(DependencyObject element, CornerRadius value) => element.SetValue(CornerRadiusProperty, value);
    public static Brush GetWash(DependencyObject element) => (Brush)element.GetValue(WashProperty);
    public static void SetWash(DependencyObject element, Brush value) => element.SetValue(WashProperty, value);
}

public sealed class NotConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}

internal static class Theme
{
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    public static Color Color(string key) => Brush(key) is SolidColorBrush solid ? solid.Color : Colors.Gray;
}
