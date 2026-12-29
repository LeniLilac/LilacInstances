using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using LilacInstances.Core;
using LilacInstances.Windows;

namespace LilacInstances.App;

public partial class MainWindow : Window
{
    public static readonly DependencyProperty IsCompactProperty =
        DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    private const double CompactWidth = 760;

    private readonly InstanceManagerClient client = InstanceManagerClient.CreateDefault();
    private readonly ObservableCollection<InstanceTile> tiles = [];
    private readonly DispatcherTimer messageTimer = new();
    private readonly Button topRepair = new() { Content = "Repair", Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button topDiagnostics = new() { Content = "Copy diagnostics" };
    private InstanceManagerSnapshot? snapshot;
    private ActionText? busy;
    private TaskCompletionSource<bool>? dialog;

    public MainWindow()
    {
        InitializeComponent();
        InstanceList.ItemsSource = tiles;
        AgentList.ItemsSource = tiles;
        VersionText.Text = AppVersionLabel();
        string cli = Path.Combine(IsPreview ? @"C:\LilacInstances" : AppContext.BaseDirectory, "lilac-instances.exe");
        ClaudeCommand.Text = $"claude mcp add --scope user lilac-instances -- \"{cli}\" mcp";
        CodexCommand.Text = $"codex mcp add lilac-instances -- \"{cli}\" mcp";

        topRepair.Click += Repair_Click;
        topDiagnostics.Click += Doctor_Click;
        TopBar.Actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { topDiagnostics, topRepair } };
        BottomBar.Closed += (_, _) => ClearMessage();
        messageTimer.Tick += (_, _) => ClearMessage();
        ShowPage();

        SizeChanged += (_, _) => UpdateNavigationWidth();
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += async (_, _) => await RefreshAsync();
        Activated += async (_, _) => { if (busy is null && dialog is null && snapshot is not null) await RefreshAsync(probeHealth: false); };
    }

    /// <summary>True while the window is too narrow for navigation labels.</summary>
    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    // ───────────────────────── Title bar ─────────────────────────

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Windows can paint every title bar in the accent colour. "None" leaves this one unpainted, so it shows the same
        // background as the rest of the window. Windows 10 doesn't know the attribute and ignores it.
        int none = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 35 /* DWMWA_CAPTION_COLOR */, ref none, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    // ───────────────────────── State → UI ─────────────────────────

    private async Task RefreshAsync(bool probeHealth = true)
    {
        try
        {
            snapshot = PreviewSnapshot() ?? await Task.Run(() => client.GetSnapshotAsync(probeHealth));
            Render(snapshot);
        }
        catch (Exception error)
        {
            topRepair.Visibility = Visibility.Collapsed;
            topDiagnostics.Visibility = Visibility.Visible;
            TopBar.Show(Severity.Error, "Could not read status", error.Message);
        }
    }

    private void Render(InstanceManagerSnapshot value)
    {
        LocalSessionStatus status = value.Status;
        bool setUp = status.State != LocalSessionState.Absent;
        bool working = busy is not null || status.State is LocalSessionState.Installing or LocalSessionState.Removing;
        int max = LocalSessionSetupVerbPolicy.MaxInstances;

        (string title, Severity severity) = status.State switch
        {
            LocalSessionState.Absent => ("Not set up", Severity.Info),
            LocalSessionState.Ready => ("Ready", Severity.Success),
            LocalSessionState.Degraded => ("Needs attention", Severity.Warning),
            LocalSessionState.Installing => ("Setting up", Severity.Info),
            LocalSessionState.Removing => ("Removing", Severity.Info),
            LocalSessionState.RecoveryRequired => ("Recovery required", Severity.Error),
            _ => (status.State.ToString(), Severity.Error),
        };

        // Top bar: progress first, then anything that needs the owner.
        bool failedSetup = !setUp && (status.Problems.Count > 0 || status.StatusCode != "absent");
        bool attention = !working && (failedSetup || (setUp && (status.State != LocalSessionState.Ready || status.Problems.Count > 0)));
        topRepair.Visibility = attention && setUp ? Visibility.Visible : Visibility.Collapsed;
        topDiagnostics.Visibility = attention ? Visibility.Visible : Visibility.Collapsed;
        if (busy is not null)
            TopBar.Show(Severity.Info, busy.Working, "Approve the Windows prompt. This can take a minute while Remote Desktop restarts.", busy: true);
        else if (working)
            TopBar.Show(Severity.Info, title, status.Detail, status.Problems, busy: true);
        else if (failedSetup)
            TopBar.Show(Severity.Warning, "Setup didn't go through", status.Detail, status.Problems);
        else if (attention)
            TopBar.Show(severity == Severity.Success ? Severity.Warning : severity, title, status.Detail, status.Problems);
        else
            TopBar.Hide();
        SystemBadge.Visibility = attention ? Visibility.Visible : Visibility.Collapsed;

        // Instances and Agent control pages
        SetupPanel.Visibility = setUp ? Visibility.Collapsed : Visibility.Visible;
        InstancesPanel.Visibility = setUp ? Visibility.Visible : Visibility.Collapsed;
        SetupButton.IsEnabled = !working;
        InstanceList.IsEnabled = AgentList.IsEnabled = !working;
        UpdateTiles(value);
        EmptyText.Visibility = AgentEmptyText.Visibility = tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AddButton.IsEnabled = !working && status.State == LocalSessionState.Ready && value.Profiles.Count < max;
        AddButton.ToolTip = value.Profiles.Count >= max ? $"All {max} instances are in use"
            : AddButton.IsEnabled ? $"{value.Profiles.Count} of {max} in use"
            : working ? "Wait for the current change to finish"
            : "Instances can be added once the status is Ready";

        // System page
        StatusValue.Text = busy is null ? title : "Working";
        StatusHint.Text = status.Detail;
        StatusCode.Text = status.StatusCode;
        SetCheck(LoopbackValue, LoopbackHint, setUp, status.LoopbackIsolationPassed,
            "This PC only", "Instances answer on 127.0.0.x. Firewall rules block port 33991 from the network.",
            "The listener or its firewall rules aren't as setup left them. Choose Repair.");
        SetCheck(CompatValue, CompatHint, setUp, status.CompatibilityPassed,
            "Supported", "TermWrap works with this Windows version's Remote Desktop service.",
            "TermWrap is missing patches for this Windows version, usually after an update. Choose Repair.");
        RepairButton.IsEnabled = RemoveAllButton.IsEnabled = !working && setUp;

        if (!messageTimer.IsEnabled) ShowReadyBar();
    }

    /// <summary>Updates existing tiles in place so expanded cards and keyboard focus survive a refresh.</summary>
    private void UpdateTiles(InstanceManagerSnapshot value)
    {
        bool canOpen = value.Status.CanOpenInteractiveSession;
        for (int index = tiles.Count - 1; index >= 0; index--)
        {
            if (value.Profiles.All(entry => entry.Profile.Id != tiles[index].Id)) tiles.RemoveAt(index);
        }
        for (int index = 0; index < value.Profiles.Count; index++)
        {
            InstanceProfileStatus entry = value.Profiles[index];
            if (tiles.FirstOrDefault(tile => tile.Id == entry.Profile.Id) is { } existing)
            {
                existing.Update(entry, canOpen);
                tiles.Move(tiles.IndexOf(existing), index);
            }
            else
            {
                tiles.Insert(index, new InstanceTile(entry, canOpen, SaveDisplaySize));
            }
        }
    }

    private static void SetCheck(TextBlock value, TextBlock hint, bool setUp, bool ok, string okValue, string okHint, string failHint)
    {
        value.Text = !setUp ? "Not checked" : ok ? okValue : "Check failed";
        hint.Text = !setUp ? "Checked once setup has run." : ok ? okHint : failHint;
        value.SetResourceReference(TextBlock.ForegroundProperty, setUp && !ok ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush");
    }

    private void UpdateNavigationWidth()
    {
        IsCompact = ActualWidth < CompactWidth;
        NavColumn.Width = new GridLength(IsCompact ? 56 : 208);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (AboutPage is null) return; // Still loading the XAML.
        ShowPage();
    }

    private void ShowPage()
    {
        InstancesPage.Visibility = NavInstances.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SystemPage.Visibility = NavSystem.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AgentsPage.Visibility = NavAgents.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = NavAbout.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (!messageTimer.IsEnabled) ShowReadyBar();
    }

    // ───────────────────────── Bottom bar ─────────────────────────

    private void ShowMessage(Severity severity, string title, string message = "", double seconds = 6)
    {
        messageTimer.Stop();
        messageTimer.Interval = TimeSpan.FromSeconds(seconds);
        messageTimer.Start();
        BottomBar.Show(severity, title, message, closable: true);
    }

    private void ClearMessage()
    {
        messageTimer.Stop();
        ShowReadyBar();
    }

    /// <summary>What the bottom bar says when there is no message: that everything is fine, on the Instances page only.</summary>
    private void ShowReadyBar()
    {
        bool ready = busy is null && NavInstances.IsChecked == true && snapshot?.Status is { State: LocalSessionState.Ready, Problems.Count: 0 };
        if (ready) BottomBar.Show(Severity.Success, "Ready", "Instances answer on this PC only, and this Windows version is supported.");
        else BottomBar.Hide();
    }

    // ───────────────────────── Actions ─────────────────────────

    /// <summary>What the app says while an action runs, when it worked and when it didn't.</summary>
    private sealed record ActionText(string Working, string Done, string Failed);

    private async Task RunAsync(ActionText text, Func<Task<HelperResult>> action)
    {
        busy = text;
        ClearMessage();
        if (snapshot is not null) Render(snapshot);
        try
        {
            HelperResult result = await Task.Run(IsPreview ? PreviewAction : action);
            snapshot = result.Snapshot;
            busy = null;
            Render(snapshot);
            if (result.Succeeded)
            {
                ShowMessage(Severity.Success, text.Done);
            }
            else
            {
                string detail = result.FailureDetail + (result.LogPath is null ? string.Empty : $"\n\nLog: {result.LogPath}");
                if (await ShowDialogAsync(text.Failed, detail, "Copy diagnostics", "Close")) await CopyDiagnosticsAsync();
            }
        }
        catch (Win32Exception declined) when (declined.NativeErrorCode == 1223)
        {
            ShowMessage(Severity.Warning, "Nothing changed", "The Windows prompt was declined.");
        }
        catch (Exception error)
        {
            ShowMessage(Severity.Error, text.Failed, error.Message, 12);
        }
        finally
        {
            busy = null;
            await RefreshAsync();
        }
    }

    private async void Setup_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(new("Setting up", "Setup finished", "Setup failed"), () => client.InstallAsync());

    private async void Add_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(new("Adding an instance", "Instance added", "Couldn't add an instance"), () => client.AddAsync());

    private async void Repair_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(new("Repairing", "Repair finished", "Repair failed"), () => client.RepairAsync());

    private async void RemoveAll_Click(object sender, RoutedEventArgs e)
    {
        if (!await ShowDialogAsync("Remove all instances?",
                "This deletes every instance's Windows account and profile folder, including anything signed in or saved inside them, " +
                "and restores the original Remote Desktop settings.",
                "Remove all", "Cancel")) return;
        await RunAsync(new("Removing all instances", "All instances removed", "Couldn't remove everything"), () => client.RemoveAllAsync());
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        InstanceTile tile = TileOf(sender);
        if (!await ShowDialogAsync($"Remove {tile.Title}?",
                "Its Windows account and profile folder are deleted. Anything saved or signed in inside it is lost.",
                "Remove", "Cancel")) return;
        await RunAsync(new($"Removing {tile.Title}", $"{tile.Title} removed", $"Couldn't remove {tile.Title}"), () => client.RemoveAsync(tile.Id));
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        InstanceTile tile = TileOf(sender);
        await RunAsync(new($"Signing out {tile.Title}", $"{tile.Title} signed out", $"Couldn't sign out {tile.Title}"), () => client.SignOutAsync(tile.Id));
    }

    private async void AgentControl_Click(object sender, RoutedEventArgs e)
    {
        InstanceTile tile = TileOf(sender);
        bool allow = !tile.AgentControl;
        tile.Invalidate(); // Keep the switch where it was until the change is confirmed and saved.
        if (allow && !await ShowDialogAsync($"Let agents control {tile.Title}?",
                "AI agents and scripts running under your Windows account will be able to see this instance's screen, use its mouse and keyboard, " +
                "and start programs in it, including anything signed in there. Your own desktop, mouse and keyboard aren't affected.\n\n" +
                "You can turn it off again at any time.",
                "Allow", "Cancel", defaultToClose: false)) return;
        try
        {
            if (!IsPreview) await Task.Run(() => client.SetAgentControlAsync(tile.Id, allow));
            else PreviewAgentControl[tile.Id] = allow;
            ShowMessage(Severity.Success, allow ? $"Agents can control {tile.Title}" : $"Agent control is off for {tile.Title}",
                allow ? "It works while the instance's window is open." : string.Empty);
        }
        catch (Exception error)
        {
            ShowMessage(Severity.Error, "Couldn't change agent control", error.Message, 12);
        }
        await RefreshAsync();
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        InstanceTile tile = TileOf(sender);
        try
        {
            if (IsPreview) await Task.Delay(300);
            else await Task.Run(() => client.OpenAsync(tile.Id));
            ShowMessage(Severity.Info, $"Opening {tile.Title}", "Don't minimize its window while something inside needs to keep drawing.", 8);
        }
        catch (Exception error)
        {
            ShowMessage(Severity.Error, $"Couldn't open {tile.Title}", error.Message, 12);
        }
    }

    private void CardHeader_Click(object sender, MouseButtonEventArgs e)
    {
        InstanceTile tile = TileOf(sender);
        tile.IsExpanded = !tile.IsExpanded;
    }

    private static InstanceTile TileOf(object sender) => (InstanceTile)((FrameworkElement)sender).DataContext;

    private async void SaveDisplaySize(string id, InstanceDisplaySize size)
    {
        if (IsPreview) return;
        try
        {
            await InstanceManagerClient.SetDisplaySizeAsync(id, size);
        }
        catch (Exception error)
        {
            ShowMessage(Severity.Error, "Couldn't save the desktop size", error.Message, 12);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
        ShowMessage(Severity.Success, "Status refreshed", seconds: 3);
    }

    private async void Doctor_Click(object sender, RoutedEventArgs e) => await CopyDiagnosticsAsync();

    private async Task CopyDiagnosticsAsync()
    {
        DiagnosticsButton.IsEnabled = topDiagnostics.IsEnabled = false;
        ShowMessage(Severity.Info, "Running diagnostics", seconds: 30);
        try
        {
            DoctorReport report = await Task.Run(() => new InstanceDoctor(client.Paths).RunAsync());
            string text = JsonSerializer.Serialize(report, new JsonSerializerOptions(AtomicJsonFile.Options)
            {
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
            });
            Clipboard.SetText(text);
            int failures = report.Checks.Count(check => check.Result == DoctorCheck.Fail);
            ShowMessage(failures == 0 ? Severity.Success : Severity.Warning,
                failures == 0 ? "Diagnostics copied" : $"Diagnostics copied, {failures} failing check{(failures == 1 ? "" : "s")}",
                "Paste it into a chat or give it to an agent.", 8);
        }
        catch (Exception error)
        {
            ShowMessage(Severity.Error, "Diagnostics failed", error.Message, 12);
        }
        finally { DiagnosticsButton.IsEnabled = topDiagnostics.IsEnabled = true; }
    }

    private void Logs_Click(object sender, RoutedEventArgs e)
    {
        string folder = Directory.Exists(client.Paths.LogsRoot) ? client.Paths.LogsRoot : client.Paths.ProgramDataRoot;
        if (!Directory.Exists(folder))
        {
            ShowMessage(Severity.Info, "No logs yet", "They appear after the first setup.");
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private void CopyCommand_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText((string)((FrameworkElement)sender).Tag);
            ShowMessage(Severity.Success, "Command copied", "Run it in a terminal, then restart the agent.");
        }
        catch (Exception error)
        {
            ShowMessage(Severity.Error, "Couldn't copy the command", error.Message, 12);
        }
    }

    private void Link_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo((string)((FrameworkElement)sender).Tag) { UseShellExecute = true });

    // ───────────────────────── Dialog ─────────────────────────

    /// <summary>True when the owner picks <paramref name="primary"/>.</summary>
    /// <param name="defaultToClose">Focuses and accents the close button, so Enter alone can't delete anything.</param>
    private Task<bool> ShowDialogAsync(string title, string body, string primary, string close, bool defaultToClose = true)
    {
        dialog?.TrySetResult(false);
        dialog = new TaskCompletionSource<bool>();
        DialogTitle.Text = title;
        DialogBody.Text = body;
        DialogPrimary.Content = primary;
        DialogClose.Content = close;
        Button preferred = defaultToClose ? DialogClose : DialogPrimary;
        DialogPrimary.ClearValue(StyleProperty);
        DialogClose.ClearValue(StyleProperty);
        preferred.SetResourceReference(StyleProperty, "AccentButtonStyle");
        DialogLayer.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => preferred.Focus(), DispatcherPriority.Input);
        return dialog.Task;
    }

    private void CloseDialog(bool accepted)
    {
        if (dialog is null) return;
        TaskCompletionSource<bool> pending = dialog;
        dialog = null;
        DialogLayer.Visibility = Visibility.Collapsed;
        pending.TrySetResult(accepted);
    }

    private void DialogPrimary_Click(object sender, RoutedEventArgs e) => CloseDialog(accepted: true);
    private void DialogClose_Click(object sender, RoutedEventArgs e) => CloseDialog(accepted: false);

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && dialog is not null)
        {
            CloseDialog(accepted: false);
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && busy is null && dialog is null)
        {
            e.Handled = true;
            await RefreshAsync();
        }
    }

    private static string AppVersionLabel()
    {
        string? version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(version)) return string.Empty;
        int plus = version.IndexOf('+');
        return "Version " + (plus > 0 ? version[..plus] : version);
    }

    // ───────────────────────── Layout preview ─────────────────────────

#if DEBUG
    private static readonly string? PreviewMode = Environment.GetEnvironmentVariable("LILAC_UI_PREVIEW") is { Length: > 0 } mode ? mode : null;
#else
    private static readonly string? PreviewMode = null;
#endif

    private static bool IsPreview => PreviewMode is not null;

    private static readonly Dictionary<string, bool> PreviewAgentControl = new() { ["instance-2"] = true };

    // Debug builds only: LILAC_UI_PREVIEW renders fake state so the layout can be checked without setting up,
    // and actions pretend to run instead of starting the elevated helper.
    // 1 = ready with three instances, absent = not set up, failed = setup was rejected, degraded = needs repair (actions fail), many = eight instances.
    private static InstanceManagerSnapshot? PreviewSnapshot()
    {
        if (PreviewMode is null) return null;
        if (PreviewMode == "absent") return new InstanceManagerSnapshot(new LocalSessionStatus(), []);
        if (PreviewMode == "failed")
        {
            return new InstanceManagerSnapshot(new LocalSessionStatus
            {
                StatusCode = "preflight-rejected",
                Detail = "Windows was not changed because the preflight checks did not pass.",
                Problems = ["Remote Desktop is already enabled on this PC. Turn it off in Settings → System → Remote Desktop, then run Set up again."],
            }, []);
        }

        bool degraded = PreviewMode == "degraded";
        int count = PreviewMode == "many" ? 8 : degraded ? 2 : 3;
        InstanceSessionConnectionState[] states = [InstanceSessionConnectionState.Active, InstanceSessionConnectionState.Disconnected, InstanceSessionConnectionState.SignedOut];
        return new InstanceManagerSnapshot(
            new LocalSessionStatus
            {
                State = degraded ? LocalSessionState.Degraded : LocalSessionState.Ready,
                StatusCode = degraded ? "native-compatibility-changed" : "ready",
                Detail = degraded ? "Windows updated the Remote Desktop service since setup. Run Repair." : $"{count} instance(s) configured.",
                CompatibilityPassed = !degraded,
                LoopbackIsolationPassed = true,
                Problems = degraded ? ["termsrv.dll changed since the last compatibility probe.", "TermService is running without the TermWrap patch."] : [],
            },
            Enumerable.Range(1, count).Select(slot => new InstanceProfileStatus(
                new LocalInstanceProfile
                {
                    Id = $"instance-{slot}",
                    DisplayName = $"Instance {slot}",
                    AccountName = $"LilacInstance{slot}",
                    Slot = slot,
                    LoopbackAddress = $"127.0.0.{slot + 1}",
                },
                new InstanceSessionObservation(states[(slot - 1) % 3], slot % 3 == 0 ? null : slot + 1),
                slot == 2 ? new InstanceDisplaySize(1600, 900) : InstanceDisplaySize.Default,
                PreviewAgentControl.GetValueOrDefault($"instance-{slot}"))).ToArray());
    }

    private static async Task<HelperResult> PreviewAction()
    {
        await Task.Delay(2500);
        // In the "degraded" preview every action fails, to show the failure dialog.
        return new HelperResult(PreviewMode == "degraded" ? 1 : 0, PreviewSnapshot()!, PreviewMode == "degraded" ? @"C:\ProgramData\LilacInstances\Logs\setup-preview.log" : null);
    }
}
