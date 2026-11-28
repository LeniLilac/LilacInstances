using System.ComponentModel;
using System.IO;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LilacInstances.Core;
using LilacInstances.Windows;

namespace LilacInstances.App;

public partial class MainWindow : Window
{
    private readonly InstanceManagerClient client = InstanceManagerClient.CreateDefault();
    private InstanceManagerSnapshot? snapshot;
    private bool busy;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
        Activated += async (_, _) => { if (!busy && snapshot is not null) await RefreshAsync(probeHealth: false); };
    }

    private async Task RefreshAsync(bool probeHealth = true)
    {
        try
        {
            snapshot = await Task.Run(() => client.GetSnapshotAsync(probeHealth));
            Render(snapshot);
        }
        catch (Exception error)
        {
            StatusTitle.Text = "Could not read status";
            StatusDetail.Text = error.Message;
            StatusDot.Fill = Brush("Danger");
        }
    }

    private void Render(InstanceManagerSnapshot value)
    {
        LocalSessionStatus status = value.Status;
        StatusTitle.Text = status.State switch
        {
            LocalSessionState.Absent => "Not set up",
            LocalSessionState.Ready => "Ready",
            LocalSessionState.Degraded => "Needs attention",
            LocalSessionState.Installing => "Working…",
            LocalSessionState.Removing => "Removing…",
            LocalSessionState.RecoveryRequired => "Recovery required",
            _ => status.State.ToString(),
        };
        StatusDetail.Text = $"{status.Detail}  ({status.StatusCode})";
        StatusDot.Fill = status.State switch
        {
            LocalSessionState.Ready => Brush("Ok"),
            LocalSessionState.Absent => Brush("Muted"),
            LocalSessionState.Installing or LocalSessionState.Removing or LocalSessionState.Degraded => Brush("Warn"),
            _ => Brush("Danger"),
        };
        StatusProblems.Text = string.Join(Environment.NewLine, status.Problems.Select(problem => "• " + problem));
        StatusProblems.Visibility = status.Problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        bool setUp = status.State != LocalSessionState.Absent;
        bool working = busy || status.State is LocalSessionState.Installing or LocalSessionState.Removing;
        SetupButton.Visibility = setUp ? Visibility.Collapsed : Visibility.Visible;
        AddButton.Visibility = setUp ? Visibility.Visible : Visibility.Collapsed;
        SetupButton.IsEnabled = !working;
        AddButton.IsEnabled = !working && status.State == LocalSessionState.Ready && value.Profiles.Count < LocalSessionSetupVerbPolicy.MaxInstances;
        RepairButton.IsEnabled = !working && setUp;
        RemoveAllButton.IsEnabled = !working && setUp;
        InstanceList.IsEnabled = !working;

        InstanceList.ItemsSource = value.Profiles.Select(entry => new InstanceRow(entry, status.CanOpenInteractiveSession)).ToArray();
        EmptyText.Visibility = value.Profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunAsync(string label, Func<Task<HelperResult>> action)
    {
        busy = true;
        Footer.Text = $"{label}… approve the Windows prompt. This can take a minute (Remote Desktop restarts).";
        if (snapshot is not null) Render(snapshot);
        try
        {
            HelperResult result = await Task.Run(action);
            snapshot = result.Snapshot;
            Footer.Text = result.Succeeded
                ? $"{label} finished."
                : $"{label} failed: {result.FailureDetail}" + (result.LogPath is null ? string.Empty : $"  Log: {result.LogPath}");
            if (!result.Succeeded)
                MessageBox.Show(this, Footer.Text + "\n\nUse “Copy diagnostics” to share the full report.", "Lilac Instances", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Win32Exception declined) when (declined.NativeErrorCode == 1223)
        {
            Footer.Text = "The Windows prompt was declined; nothing changed.";
        }
        catch (Exception error)
        {
            Footer.Text = $"{label} failed: {error.Message}";
        }
        finally
        {
            busy = false;
            await RefreshAsync();
        }
    }

    private async void Setup_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this,
                "Set up turns on a Remote Desktop listener that only accepts connections from this PC (port 33991, blocked for the network by firewall rules), " +
                "patches it with TermWrap so several desktops can run at once, and creates a standard Windows account for Instance 1.\n\n" +
                "Remove all puts everything back. Continue?",
                "Set up instances", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        await RunAsync("Set up", () => client.InstallAsync());
    }

    private async void Add_Click(object sender, RoutedEventArgs e) => await RunAsync("Add instance", () => client.AddAsync());
    private async void Repair_Click(object sender, RoutedEventArgs e) => await RunAsync("Repair", () => client.RepairAsync());

    private async void RemoveAll_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this,
                "This deletes every instance's Windows account and profile folder (including anything signed in or saved inside them) and restores the original Remote Desktop settings.",
                "Remove all instances", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        await RunAsync("Remove all", () => client.RemoveAllAsync());
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        string id = (string)((Button)sender).Tag;
        if (MessageBox.Show(this,
                $"Delete {id}'s Windows account and profile folder? Anything saved or signed in inside it is lost.",
                "Remove instance", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        await RunAsync($"Remove {id}", () => client.RemoveAsync(id));
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        string id = (string)((Button)sender).Tag;
        await RunAsync($"Sign out {id}", () => client.SignOutAsync(id));
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        string id = (string)((Button)sender).Tag;
        try
        {
            await Task.Run(() => client.OpenAsync(id));
            Footer.Text = $"Opened {id}.";
        }
        catch (Exception error)
        {
            Footer.Text = $"Could not open {id}: {error.Message}";
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void Doctor_Click(object sender, RoutedEventArgs e)
    {
        DoctorButton.IsEnabled = false;
        Footer.Text = "Running diagnostics…";
        try
        {
            DoctorReport report = await Task.Run(() => new InstanceDoctor(client.Paths).RunAsync());
            string text = JsonSerializer.Serialize(report, new JsonSerializerOptions(AtomicJsonFile.Options)
            {
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
            });
            Clipboard.SetText(text);
            int failures = report.Checks.Count(check => check.Result == DoctorCheck.Fail);
            Footer.Text = $"Diagnostics copied to the clipboard ({failures} failing check(s)). Paste it into a chat or give it to an agent.";
        }
        catch (Exception error)
        {
            Footer.Text = $"Diagnostics failed: {error.Message}";
        }
        finally { DoctorButton.IsEnabled = true; }
    }

    private void Logs_Click(object sender, RoutedEventArgs e)
    {
        string folder = Directory.Exists(client.Paths.LogsRoot) ? client.Paths.LogsRoot : client.Paths.ProgramDataRoot;
        if (!Directory.Exists(folder))
        {
            Footer.Text = "No logs yet; they appear after the first Set up.";
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    private sealed class InstanceRow : INotifyPropertyChanged
    {
        private readonly InstanceProfileStatus entry;
        private InstanceDisplaySize selectedSize;

        public InstanceRow(InstanceProfileStatus entry, bool canOpen)
        {
            this.entry = entry;
            selectedSize = entry.DisplaySize;
            SizeOptions = InstanceDisplaySize.Presets.Contains(entry.DisplaySize)
                ? InstanceDisplaySize.Presets
                : [.. InstanceDisplaySize.Presets, entry.DisplaySize];
            CanOpen = canOpen;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Id => entry.Profile.Id;
        public string Title => entry.Profile.DisplayName;
        public string Subtitle => $"{entry.Profile.AccountName} · {entry.Profile.LoopbackAddress} · {SessionText}";
        public bool CanOpen { get; }
        public bool IsSignedIn => entry.Session.State is InstanceSessionConnectionState.Active or InstanceSessionConnectionState.Disconnected;
        public IReadOnlyList<InstanceDisplaySize> SizeOptions { get; }

        public Brush StateBrush => entry.Session.State switch
        {
            InstanceSessionConnectionState.Active => Brush("Ok"),
            InstanceSessionConnectionState.Disconnected => Brush("Warn"),
            _ => Brush("Muted"),
        };

        public InstanceDisplaySize SelectedSize
        {
            get => selectedSize;
            set
            {
                if (value is null || value == selectedSize) return;
                selectedSize = value;
                _ = InstanceManagerClient.SetDisplaySizeAsync(Id, value);
                OnPropertyChanged();
            }
        }

        private string SessionText => entry.Session.State switch
        {
            InstanceSessionConnectionState.Active => "connected",
            InstanceSessionConnectionState.Disconnected => "running, viewport closed",
            InstanceSessionConnectionState.SignedOut => "signed out",
            _ => "unknown",
        };

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
