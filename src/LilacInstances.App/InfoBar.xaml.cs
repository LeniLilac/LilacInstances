using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LilacInstances.App;

public enum Severity { Info, Success, Warning, Error }

/// <summary>A coloured message strip like WinUI's InfoBar, which WPF doesn't ship.</summary>
public partial class InfoBar : UserControl
{
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public InfoBar()
    {
        InitializeComponent();
        Visibility = Visibility.Collapsed;
    }

    public event EventHandler? Closed;

    /// <summary>Buttons at the right end.</summary>
    public object? Actions
    {
        get => ActionHost.Content;
        set => ActionHost.Content = value;
    }

    public void Show(Severity severity, string title, string message, IReadOnlyList<string>? problems = null, bool busy = false, bool closable = false)
    {
        (string tone, string glyph, bool icon) = severity switch
        {
            Severity.Success => ("Success", "\uE73E", true),
            Severity.Warning => ("Caution", "!", false),
            Severity.Error => ("Critical", "\uE711", true),
            _ => ("Attention", "i", false),
        };
        // Resource references rather than brushes, so a light/dark switch recolours a visible bar.
        Chrome.SetResourceReference(Border.BackgroundProperty, $"SystemFillColor{tone}BackgroundBrush");
        Badge.SetResourceReference(Shape.FillProperty, $"SystemFillColor{tone}Brush");
        Glyph.Text = glyph;
        Glyph.FontFamily = icon ? IconFont : FontFamily;
        Glyph.FontSize = icon ? 9 : 12;
        Glyph.FontWeight = icon ? FontWeights.Normal : FontWeights.Bold;

        TitleRun.Text = title;
        MessageRun.Text = message;
        ProblemList.ItemsSource = problems;
        ProblemList.Visibility = problems is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CloseButton.Visibility = closable ? Visibility.Visible : Visibility.Collapsed;
        Visibility = Visibility.Visible;
    }

    public void Hide()
    {
        Progress.IsIndeterminate = false;
        Visibility = Visibility.Collapsed;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        Closed?.Invoke(this, EventArgs.Empty);
    }
}
