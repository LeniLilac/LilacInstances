using System.Windows;

namespace LilacInstances.App;

/// <summary>
/// ThemeMode="System" (App.xaml) loads WPF's Windows 11 styles, which follow the user's light/dark mode,
/// accent colour and high contrast on their own. The app adds no colours of its own.
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.ToString(), "LilacInstances error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
#if DEBUG
        // Debug builds: LILAC_UI_THEME=light|dark overrides Windows, for checking both.
#pragma warning disable WPF0001 // ThemeMode is still marked experimental when set from code.
        switch (Environment.GetEnvironmentVariable("LILAC_UI_THEME"))
        {
            case "light": ThemeMode = ThemeMode.Light; break;
            case "dark": ThemeMode = ThemeMode.Dark; break;
        }
#pragma warning restore WPF0001
#endif
        base.OnStartup(e);
    }
}
