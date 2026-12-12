using System.Windows;
using Microsoft.Win32;

namespace LilacInstances.App;

public partial class App : Application
{
    /// <summary>True while the dark palette is applied.</summary>
    public bool IsDark { get; private set; } = true;

    /// <summary>Raised after the palette changes, so code-built brushes can be refreshed.</summary>
    public event EventHandler? ThemeChanged;

    public static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.ToString(), "LilacInstances error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        ApplyTheme();
        base.OnStartup(e);
    }

    /// <summary>Follows Windows' "app mode" (Settings → Personalization → Colors).</summary>
    public void ApplyTheme()
    {
        bool dark = PreferDark();
        if (dark == IsDark) return;
        IsDark = dark;
        Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative),
        };
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool PreferDark()
    {
#if DEBUG
        // Debug builds: LILAC_UI_THEME=light|dark overrides Windows, for checking both palettes.
        switch (Environment.GetEnvironmentVariable("LILAC_UI_THEME"))
        {
            case "light": return false;
            case "dark": return true;
        }
#endif
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int light || light == 0;
        }
        catch (Exception)
        {
            return true;
        }
    }
}
