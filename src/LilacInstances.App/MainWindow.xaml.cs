using System.ComponentModel;
using System.IO;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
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
        SourceInitialized += (_, _) => ApplyDarkTitleBar();
        Loaded += async (_, _) => await RefreshAsync();
        Activated += async (_, _) => { if (!busy && snapshot is not null) await RefreshAsync(probeHealth: false); };
    }

    private async Task RefreshAsync(bool probeHealth = true)
    {
        try
        {
            snapshot = PreviewSnapshot() ?? await Task.Run(() => client.GetSnapshotAsync(probeHealth));
            Render(snapshot);
        }
        catch (Exception error)
        {
            StatusTitle.Text = "Could not read status";
            StatusDetail.Text = error.Message;
            SetStatusIcon("", "Danger");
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
        switch (status.State)
        {
            case LocalSessionState.Ready: SetStatusIcon("", "Ok"); break;
            case LocalSessionState.Absent: SetStatusIcon("", "Neutral"); break;
            case LocalSessionState.Installing or LocalSessionState.Removing: SetStatusIcon("", "Warn"); break;
            case LocalSessionState.Degraded: SetStatusIcon("", "Warn"); break;
            default: SetStatusIcon("", "Danger"); break;
        }
        StatusProblems.Text = string.Join(Environment.NewLine, status.Problems.Select(problem => "• " + problem));
        ProblemsPanel.Visibility = status.Problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        bool setUp = status.State != LocalSessionState.Absent;
        bool working = busy || status.State is LocalSessionState.Installing or LocalSessionState.Removing;
        SetupButton.Visibility = setUp ? Visibility.Collapsed : Visibility.Visible;
        AddButton.Visibility = setUp ? Visibility.Visible : Visibility.Collapsed;
        SetupButton.IsEnabled = !working;
        AddButton.IsEnabled = !working && status.State == LocalSessionState.Ready && value.Profiles.Count < LocalSessionSetupVerbPolicy.MaxInstances;
        RepairButton.IsEnabled = !working && setUp;
        RemoveAllButton.IsEnabled = !working && setUp;
        RepairButton.Visibility = RemoveAllButton.Visibility = setUp ? Visibility.Visible : Visibility.Collapsed;
        InstanceList.IsEnabled = !working;
        BusyBar.Visibility = working ? Visibility.Visible : Visibility.Hidden;

        InstanceList.ItemsSource = value.Profiles.Select(entry => new InstanceRow(entry, status.CanOpenInteractiveSession)).ToArray();
        bool empty = value.Profiles.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ListScroller.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Text = setUp ? "No instances" : "Not set up yet";
        EmptyHint.Text = setUp
            ? "Add an instance to get a separate desktop with its own Windows account."
            : $"Set up creates Instance 1. Add more any time, up to {LocalSessionSetupVerbPolicy.MaxInstances}.";
        CountText.Text = empty ? string.Empty : $"{value.Profiles.Count} OF {LocalSessionSetupVerbPolicy.MaxInstances}";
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

    // Debug builds only: LILAC_UI_PREVIEW=1 renders fake instances so the layout can be checked without setting up.
    private static InstanceManagerSnapshot? PreviewSnapshot()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("LILAC_UI_PREVIEW") != "1") return null;
        InstanceSessionConnectionState[] states = [InstanceSessionConnectionState.Active, InstanceSessionConnectionState.Disconnected, InstanceSessionConnectionState.SignedOut];
        return new InstanceManagerSnapshot(
            new LocalSessionStatus
            {
                State = LocalSessionState.Ready,
                StatusCode = "ready",
                Detail = "Ready. Instances open on this PC only.",
                CompatibilityPassed = true,
                LoopbackIsolationPassed = true,
            },
            states.Select((state, index) => new InstanceProfileStatus(
                LocalInstanceProfileProvisionerPreview(index + 1),
                new InstanceSessionObservation(state, state == InstanceSessionConnectionState.SignedOut ? null : index + 2),
                index == 1 ? new InstanceDisplaySize(1600, 900) : InstanceDisplaySize.Default)).ToArray());

        static LocalInstanceProfile LocalInstanceProfileProvisionerPreview(int slot) => new()
        {
            Id = $"instance-{slot}",
            DisplayName = $"Instance {slot}",
            AccountName = $"LilacInstance{slot}",
            Slot = slot,
            LoopbackAddress = $"127.0.0.{slot + 1}",
        };
#else
        return null;
#endif
    }

    private void SetStatusIcon(string glyph, string tone)
    {
        StatusIcon.Text = glyph;
        StatusIcon.Foreground = Brush(tone);
        StatusHalo.Background = Brush(tone + "Soft");
    }

    private void ApplyDarkTitleBar()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        // DWMWA_USE_IMMERSIVE_DARK_MODE, then caption / text / border colours (COLORREF 0x00BBGGRR).
        SetAttribute(hwnd, 20, 1);
        SetAttribute(hwnd, 35, 0x00181114);
        SetAttribute(hwnd, 36, 0x00F4EAEE);
        SetAttribute(hwnd, 34, 0x0039292F);

        static void SetAttribute(IntPtr hwnd, int attribute, int value) =>
            _ = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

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
        public int Slot => entry.Profile.Slot;
        public string AccountName => entry.Profile.AccountName;
        public string Address => entry.Profile.LoopbackAddress;
        public bool CanOpen { get; }
        public bool IsSignedIn => entry.Session.State is InstanceSessionConnectionState.Active or InstanceSessionConnectionState.Disconnected;
        public IReadOnlyList<InstanceDisplaySize> SizeOptions { get; }

        public Brush StateBrush => entry.Session.State switch
        {
            InstanceSessionConnectionState.Active => Brush("Ok"),
            InstanceSessionConnectionState.Disconnected => Brush("Warn"),
            _ => Brush("Neutral"),
        };

        public Brush StateSoftBrush => entry.Session.State switch
        {
            InstanceSessionConnectionState.Active => Brush("OkSoft"),
            InstanceSessionConnectionState.Disconnected => Brush("WarnSoft"),
            _ => Brush("NeutralSoft"),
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

        public string StateText => entry.Session.State switch
        {
            InstanceSessionConnectionState.Active => "Connected",
            InstanceSessionConnectionState.Disconnected => "Running in background",
            InstanceSessionConnectionState.SignedOut => "Signed out",
            _ => "Unknown",
        };

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
