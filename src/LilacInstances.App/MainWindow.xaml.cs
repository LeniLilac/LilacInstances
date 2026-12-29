using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LilacInstances.Core;
using LilacInstances.Windows;

namespace LilacInstances.App;

public partial class MainWindow : Window
{
    public static readonly DependencyProperty TileColumnsProperty =
        DependencyProperty.Register(nameof(TileColumns), typeof(int), typeof(MainWindow), new PropertyMetadata(3));

    private const double MinTileWidth = 268;
    private const string SpinnerGlyph = "\uE895";

    private readonly InstanceManagerClient client = InstanceManagerClient.CreateDefault();
    private readonly DispatcherTimer toastTimer = new();
    private InstanceManagerSnapshot? snapshot;
    private string? busyLabel;
    private TaskCompletionSource<DialogChoice>? dialog;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = AppVersionLabel();
        toastTimer.Tick += (_, _) => HideToast();
        SourceInitialized += (_, _) => InitializeWindowFrame();
        StateChanged += (_, _) => UpdateMaximizedLayout();
        // ViewportWidth lags SizeChanged, so reflow when the viewport itself changes.
        ContentScroller.ScrollChanged += (_, e) => { if (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0) UpdateContentLayout(); };
        Banner.SizeChanged += (_, _) => UpdateContentLayout();
        Banner.IsVisibleChanged += (_, _) => Dispatcher.BeginInvoke(UpdateContentLayout, DispatcherPriority.Loaded);
        StatusPill.SizeChanged += (_, _) => PositionSystemPopup();
        PreviewKeyDown += OnPreviewKeyDown;
        App.Current.ThemeChanged += OnThemeChanged;
        Closed += (_, _) => App.Current.ThemeChanged -= OnThemeChanged;
        Loaded += async (_, _) => await RefreshAsync();
        Activated += async (_, _) => { if (busyLabel is null && dialog is null && snapshot is not null) await RefreshAsync(probeHealth: false); };
    }

    public int TileColumns
    {
        get => (int)GetValue(TileColumnsProperty);
        set => SetValue(TileColumnsProperty, value);
    }

    private bool Busy => busyLabel is not null;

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
            ShowBanner("Danger", "\uEA39", "Could not read status", error.Message, problems: null, repair: false, diagnostics: true);
            SetPill("Error", "Danger", pulse: false);
        }
    }

    private void Render(InstanceManagerSnapshot value)
    {
        LocalSessionStatus status = value.Status;
        bool setUp = status.State != LocalSessionState.Absent;
        bool helperRunning = status.State is LocalSessionState.Installing or LocalSessionState.Removing;
        bool working = Busy || helperRunning;
        int max = LocalSessionSetupVerbPolicy.MaxInstances;

        (string title, string tone, string glyph) = status.State switch
        {
            LocalSessionState.Absent => ("Not set up", "Neutral", "\uE7E8"),
            LocalSessionState.Ready => ("Ready", "Ok", "\uE73E"),
            LocalSessionState.Degraded => ("Needs attention", "Warn", "\uE7BA"),
            LocalSessionState.Installing => ("Setting up…", "Accent", SpinnerGlyph),
            LocalSessionState.Removing => ("Removing…", "Accent", SpinnerGlyph),
            LocalSessionState.RecoveryRequired => ("Recovery required", "Danger", "\uE90F"),
            _ => (status.State.ToString(), "Danger", "\uEA39"),
        };

        // Title-bar pill and its popover
        SetPill(Busy ? "Working…" : title, Busy ? "Accent" : tone, pulse: working);
        PopTitle.Text = title;
        PopDetail.Text = status.Detail;
        PopIcon.Text = glyph;
        PopIcon.Foreground = Theme.Brush(tone);
        PopHalo.Background = Theme.Brush(tone + "Soft");
        Spin(PopIcon, glyph == SpinnerGlyph);
        SetCheck(LoopbackIcon, LoopbackText, LoopbackHint, setUp, status.LoopbackIsolationPassed,
            "Local only", "Answers on 127.0.0.x only; firewall rules block port 33991 from the network.",
            "Local-only check failing", "The listener or its firewall rules aren't as setup left them. Run Repair.");
        SetCheck(CompatIcon, CompatText, CompatHint, setUp, status.CompatibilityPassed,
            "Compatible with this Windows build", "TermWrap patched this Windows build's Remote Desktop service.",
            "Not compatible with this Windows build", "TermWrap is missing patches for this build, usually after a Windows update. Run Repair.");
        CodeText.Text = status.StatusCode;
        RepairButton.IsEnabled = !working && setUp;
        RemoveAllButton.IsEnabled = !working && setUp;

        // Banner: progress first, then anything that needs the user's attention.
        if (Busy)
            ShowBanner("Accent", SpinnerGlyph, $"{busyLabel}…", "Approve the Windows prompt. This can take a minute while Remote Desktop restarts.", null, repair: false, diagnostics: false);
        else if (helperRunning)
            ShowBanner("Accent", SpinnerGlyph, title, status.Detail, status.Problems, repair: false, diagnostics: false);
        else if (setUp && status.State != LocalSessionState.Ready)
            ShowBanner(tone, glyph, title, status.Detail, status.Problems, repair: true, diagnostics: true);
        else if (status.Problems.Count > 0 || (!setUp && status.StatusCode != "absent"))
            ShowBanner("Warn", "\uE7BA", setUp ? title : "Setup didn't go through", $"{status.Detail}  ({status.StatusCode})", status.Problems, repair: setUp, diagnostics: true);
        else
            Banner.Visibility = Visibility.Collapsed;

        // Content
        WelcomePanel.Visibility = setUp ? Visibility.Collapsed : Visibility.Visible;
        InstancesSection.Visibility = setUp ? Visibility.Visible : Visibility.Collapsed;
        bool canAdd = !working && status.State == LocalSessionState.Ready && value.Profiles.Count < max;
        SetupButton.IsEnabled = !working;
        AddButton.IsEnabled = canAdd;
        InstanceList.IsEnabled = !working;
        SetBusyBar(working);

        var tiles = new List<object>(value.Profiles.Select(entry => new InstanceTile(entry, status.CanOpenInteractiveSession)));
        if (value.Profiles.Count < max)
        {
            string hint = canAdd ? "Create another instance with its own Windows account"
                : working ? "Wait for the current change to finish"
                : "Instances can be added once status is Ready";
            tiles.Add(new AddInstanceTile(value.Profiles.Count, max, canAdd, hint));
        }
        InstanceList.ItemsSource = tiles;
        CountText.Text = $"{value.Profiles.Count} / {max}";
    }

    private void SetPill(string text, string tone, bool pulse)
    {
        PillText.Text = text;
        PillDot.Fill = Theme.Brush(tone);
        PillPulse.Fill = Theme.Brush(tone);
        var scale = (ScaleTransform)PillPulse.RenderTransform;
        if (!pulse)
        {
            PillPulse.BeginAnimation(OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            PillPulse.Opacity = 0;
            return;
        }
        var duration = TimeSpan.FromSeconds(1.6);
        PillPulse.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 0, duration) { RepeatBehavior = RepeatBehavior.Forever });
        var grow = new DoubleAnimation(0.6, 1.9, duration) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    private static void SetCheck(TextBlock icon, TextBlock title, TextBlock hint, bool setUp, bool ok,
        string okTitle, string okHint, string failTitle, string failHint)
    {
        if (!setUp)
        {
            icon.Text = "\uE9CE";
            icon.Foreground = Theme.Brush("Faint");
            title.Text = okTitle;
            title.Foreground = Theme.Brush("Muted");
            hint.Text = "Checked once setup has run.";
            return;
        }
        icon.Text = ok ? "\uE73E" : "\uE7BA";
        icon.Foreground = Theme.Brush(ok ? "Ok" : "Warn");
        title.Text = ok ? okTitle : failTitle;
        title.Foreground = Theme.Brush("Text");
        hint.Text = ok ? okHint : failHint;
    }

    private void ShowBanner(string tone, string glyph, string title, string detail, IReadOnlyList<string>? problems, bool repair, bool diagnostics)
    {
        Banner.Visibility = Visibility.Visible;
        Banner.Background = Theme.Brush(tone + "Soft");
        Banner.BorderBrush = Theme.Brush(tone + "Edge");
        BannerHalo.Background = Theme.Brush(tone + "Soft");
        BannerIcon.Text = glyph;
        BannerIcon.Foreground = Theme.Brush(tone);
        Spin(BannerIcon, glyph == SpinnerGlyph);
        BannerTitle.Text = title;
        BannerDetail.Text = detail;
        BannerDetail.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        bool hasProblems = problems is { Count: > 0 };
        BannerProblems.Text = hasProblems ? string.Join(Environment.NewLine, problems!.Select(problem => "•  " + problem)) : string.Empty;
        BannerProblems.Visibility = hasProblems ? Visibility.Visible : Visibility.Collapsed;
        BannerRepair.Visibility = repair ? Visibility.Visible : Visibility.Collapsed;
        BannerDiagnostics.Visibility = diagnostics ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void Spin(UIElement element, bool spinning)
    {
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        if (element.RenderTransform is not RotateTransform rotate)
            element.RenderTransform = rotate = new RotateTransform();
        rotate.BeginAnimation(RotateTransform.AngleProperty, spinning
            ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.2)) { RepeatBehavior = RepeatBehavior.Forever }
            : null);
    }

    private void SetBusyBar(bool on, bool rebuild = false)
    {
        if (!rebuild && on == (BusyBar.Visibility == Visibility.Visible)) return;
        BusyBar.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        if (!on)
        {
            BusyBar.Background = null;
            return;
        }

        // A soft highlight sweeping left to right.
        Color accent = Theme.Color("Accent");
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        double[] offsets = [-0.45, -0.2, 0.05];
        byte[] alphas = [0, 255, 0];
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        for (int i = 0; i < offsets.Length; i++)
        {
            var stop = new GradientStop(Color.FromArgb(alphas[i], accent.R, accent.G, accent.B), offsets[i]);
            brush.GradientStops.Add(stop);
            stop.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(offsets[i], offsets[i] + 1.45, TimeSpan.FromSeconds(1.6))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = ease,
            });
        }
        BusyBar.Background = brush;
    }

    private void UpdateContentLayout()
    {
        // Content margins are 36 on each side; the grid bleeds 8 on each side for the cards' own margins.
        double available = ContentScroller.ViewportWidth - 72 + 16;
        TileColumns = Math.Clamp((int)(available / (MinTileWidth + 16)), 1, 8);
        // The welcome panel fills the window so its content sits in the middle.
        double banner = Banner.Visibility == Visibility.Visible ? Banner.ActualHeight + 14 : 0;
        WelcomePanel.MinHeight = Math.Max(0, ContentScroller.ViewportHeight - 6 - 36 - 10 - banner);
    }

    private void PositionSystemPopup()
    {
        // Right-align the popover's card (inset 16 for its shadow) with the pill.
        SystemPopup.HorizontalOffset = StatusPill.ActualWidth - SystemPopupBody.Width + 16;
        SystemPopup.VerticalOffset = 4;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        ApplyFrameTheme(new WindowInteropHelper(this).Handle);
        if (snapshot is not null) Render(snapshot);
        SetBusyBar(BusyBar.Visibility == Visibility.Visible, rebuild: true);
    }

    // ───────────────────────── Toast ─────────────────────────

    private void ShowToast(string text, string tone = "Ok", double seconds = 4.5)
    {
        ToastText.Text = text;
        ToastDot.Fill = Theme.Brush(tone);
        toastTimer.Stop();
        toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        toastTimer.Start();
        if (Toast.Visibility == Visibility.Visible && Toast.Opacity > 0.5) return;
        Toast.Visibility = Visibility.Visible;
        Animate(Toast, OpacityProperty, 1, 0.2);
        var move = (TranslateTransform)Toast.RenderTransform;
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromSeconds(0.28))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    private void HideToast()
    {
        toastTimer.Stop();
        var fade = new DoubleAnimation(0, TimeSpan.FromSeconds(0.18));
        fade.Completed += (_, _) => { if (!toastTimer.IsEnabled) Toast.Visibility = Visibility.Collapsed; };
        Toast.BeginAnimation(OpacityProperty, fade);
        Animate((TranslateTransform)Toast.RenderTransform, TranslateTransform.YProperty, 8, 0.18);
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e) => HideToast();

    // ───────────────────────── Actions ─────────────────────────

    private async Task RunAsync(string label, Func<Task<HelperResult>> action)
    {
        StatusPill.IsChecked = false;
        busyLabel = label;
        if (snapshot is not null) Render(snapshot);
        try
        {
            HelperResult result = await Task.Run(IsPreview ? PreviewAction : action);
            snapshot = result.Snapshot;
            if (result.Succeeded)
            {
                ShowToast($"{label} finished.");
            }
            else
            {
                busyLabel = null;
                Render(snapshot);
                string detail = result.FailureDetail + (result.LogPath is null ? string.Empty : $"\n\nLog: {result.LogPath}");
                if (await ShowDialogAsync($"{label} failed", detail, "Close", DialogTone.Danger, "\uEA39", cancel: null, alternate: "Copy diagnostics") == DialogChoice.Alternate)
                    await CopyDiagnosticsAsync();
            }
        }
        catch (Win32Exception declined) when (declined.NativeErrorCode == 1223)
        {
            ShowToast("The Windows prompt was declined; nothing changed.", "Warn");
        }
        catch (Exception error)
        {
            ShowToast($"{label} failed: {error.Message}", "Danger", 9);
        }
        finally
        {
            busyLabel = null;
            await RefreshAsync();
        }
    }

    private async void Setup_Click(object sender, RoutedEventArgs e)
    {
        if (await ShowDialogAsync("Set up instances",
                "Turns on a Remote Desktop listener that only accepts connections from this PC (port 33991, blocked for the network by firewall rules), " +
                "patches it with TermWrap so several desktops can run at once, and creates a standard Windows account for Instance 1.\n\n" +
                "Remove all puts everything back.",
                "Set up", DialogTone.Accent, "\uE768") != DialogChoice.Confirm) return;
        await RunAsync("Set up", () => client.InstallAsync());
    }

    private async void Add_Click(object sender, RoutedEventArgs e) => await RunAsync("Add instance", () => client.AddAsync());
    private async void Repair_Click(object sender, RoutedEventArgs e) => await RunAsync("Repair", () => client.RepairAsync());

    private async void RemoveAll_Click(object sender, RoutedEventArgs e)
    {
        StatusPill.IsChecked = false;
        if (await ShowDialogAsync("Remove all instances?",
                "This deletes every instance's Windows account and profile folder, including anything signed in or saved inside them, " +
                "and restores the original Remote Desktop settings.",
                "Remove all", DialogTone.Danger, "\uE74D") != DialogChoice.Confirm) return;
        await RunAsync("Remove all", () => client.RemoveAllAsync());
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        string id = (string)((FrameworkElement)sender).Tag;
        if (await ShowDialogAsync($"Remove {id}?",
                "Its Windows account and profile folder are deleted. Anything saved or signed in inside it is lost.",
                "Remove", DialogTone.Danger, "\uE74D") != DialogChoice.Confirm) return;
        await RunAsync($"Remove {id}", () => client.RemoveAsync(id));
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        string id = (string)((FrameworkElement)sender).Tag;
        await RunAsync($"Sign out {id}", () => client.SignOutAsync(id));
    }

    private async void AgentControl_Click(object sender, RoutedEventArgs e)
    {
        var tile = (InstanceTile)((FrameworkElement)sender).Tag;
        bool allow = !tile.AgentControl;
        if (allow && await ShowDialogAsync($"Let agents control {tile.Title}?",
                "AI agents and scripts running under your Windows account will be able to see this instance's screen, use its mouse and keyboard, " +
                "and start programs in it, including anything signed in there. Your own desktop, mouse and keyboard aren't affected.\n\n" +
                "You can stop it from this menu at any time.",
                "Allow", DialogTone.Accent, "\uE99A") != DialogChoice.Confirm) return;
        try
        {
            if (!IsPreview) await Task.Run(() => client.SetAgentControlAsync(tile.Id, allow));
            ShowToast(allow ? $"Agents can control {tile.Title} while its window is open." : $"Agent control stopped for {tile.Title}.");
        }
        catch (Exception error)
        {
            ShowToast($"Could not change agent control: {error.Message}", "Danger", 9);
        }
        await RefreshAsync();
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        string id = (string)((FrameworkElement)sender).Tag;
        try
        {
            if (IsPreview) await Task.Delay(300);
            else await Task.Run(() => client.OpenAsync(id));
            ShowToast($"Opening {id}…");
        }
        catch (Exception error)
        {
            ShowToast($"Could not open {id}: {error.Message}", "Danger", 9);
        }
    }

    private void CardMore_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        DependencyObject? node = button;
        while (node is not null && (node as FrameworkElement)?.ContextMenu is null)
            node = VisualTreeHelper.GetParent(node);
        if (node is not FrameworkElement { ContextMenu: { } menu }) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.HorizontalOffset = button.ActualWidth - 232;
        menu.IsOpen = true;
    }

    private void CardMenu_Closed(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        menu.ClearValue(ContextMenu.PlacementTargetProperty);
        menu.ClearValue(ContextMenu.PlacementProperty);
        menu.ClearValue(ContextMenu.HorizontalOffsetProperty);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        StatusPill.IsChecked = false;
        await RefreshAsync();
        ShowToast("Status refreshed.");
    }

    private async void Doctor_Click(object sender, RoutedEventArgs e)
    {
        StatusPill.IsChecked = false;
        await CopyDiagnosticsAsync();
    }

    private async Task CopyDiagnosticsAsync()
    {
        DoctorButton.IsEnabled = BannerDiagnostics.IsEnabled = false;
        ShowToast("Running diagnostics…", "Accent", 30);
        try
        {
            DoctorReport report = await Task.Run(() => new InstanceDoctor(client.Paths).RunAsync());
            string text = JsonSerializer.Serialize(report, new JsonSerializerOptions(AtomicJsonFile.Options)
            {
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
            });
            Clipboard.SetText(text);
            int failures = report.Checks.Count(check => check.Result == DoctorCheck.Fail);
            ShowToast(failures == 0
                    ? "Diagnostics copied. Paste it into a chat or give it to an agent."
                    : $"Diagnostics copied ({failures} failing check{(failures == 1 ? "" : "s")}). Paste it into a chat or give it to an agent.",
                failures == 0 ? "Ok" : "Warn", 7);
        }
        catch (Exception error)
        {
            ShowToast($"Diagnostics failed: {error.Message}", "Danger", 9);
        }
        finally { DoctorButton.IsEnabled = BannerDiagnostics.IsEnabled = true; }
    }

    private void Logs_Click(object sender, RoutedEventArgs e)
    {
        StatusPill.IsChecked = false;
        string folder = Directory.Exists(client.Paths.LogsRoot) ? client.Paths.LogsRoot : client.Paths.ProgramDataRoot;
        if (!Directory.Exists(folder))
        {
            ShowToast("No logs yet; they appear after the first Set up.", "Warn");
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    // ───────────────────────── In-app dialog ─────────────────────────

    private enum DialogTone { Accent, Danger }

    private enum DialogChoice { Confirm, Cancel, Alternate }

    private Task<DialogChoice> ShowDialogAsync(string title, string body, string confirm, DialogTone tone, string glyph,
        string? cancel = "Cancel", string? alternate = null)
    {
        dialog?.TrySetResult(DialogChoice.Cancel);
        dialog = new TaskCompletionSource<DialogChoice>();
        StatusPill.IsChecked = false;

        DialogTitle.Text = title;
        DialogBody.Text = body;
        DialogIcon.Text = glyph;
        DialogConfirm.Content = confirm;
        DialogCancel.Content = cancel;
        DialogCancel.Visibility = cancel is null ? Visibility.Collapsed : Visibility.Visible;
        DialogAlternate.Content = alternate;
        DialogAlternate.Visibility = alternate is null ? Visibility.Collapsed : Visibility.Visible;
        bool danger = tone == DialogTone.Danger;
        DialogIcon.Foreground = Theme.Brush(danger ? "Danger" : "Accent");
        DialogHalo.Background = Theme.Brush(danger ? "DangerSoft" : "AccentSoft");
        // A lone "Close" stays neutral; destructive confirmations are red.
        DialogConfirm.Style = (Style)FindResource(danger && cancel is not null ? "DangerFilled" : cancel is null ? "Secondary" : "Primary");

        DialogLayer.Visibility = Visibility.Visible;
        Animate(DialogLayer, OpacityProperty, 1, 0.16);
        var scale = (ScaleTransform)DialogBox.RenderTransform;
        Animate(scale, ScaleTransform.ScaleXProperty, 1, 0.22);
        Animate(scale, ScaleTransform.ScaleYProperty, 1, 0.22);
        // Destructive confirmations start on Cancel so Enter alone can't delete anything.
        Dispatcher.BeginInvoke(() => (danger && cancel is not null ? DialogCancel : DialogConfirm).Focus(), DispatcherPriority.Input);
        return dialog.Task;
    }

    private void CloseDialog(DialogChoice choice)
    {
        if (dialog is null) return;
        TaskCompletionSource<DialogChoice> pending = dialog;
        dialog = null;
        var fade = new DoubleAnimation(0, TimeSpan.FromSeconds(0.12));
        fade.Completed += (_, _) => { if (dialog is null) DialogLayer.Visibility = Visibility.Collapsed; };
        DialogLayer.BeginAnimation(OpacityProperty, fade);
        var scale = (ScaleTransform)DialogBox.RenderTransform;
        Animate(scale, ScaleTransform.ScaleXProperty, 0.96, 0.12);
        Animate(scale, ScaleTransform.ScaleYProperty, 0.96, 0.12);
        pending.TrySetResult(choice);
    }

    private void DialogConfirm_Click(object sender, RoutedEventArgs e) => CloseDialog(DialogChoice.Confirm);
    private void DialogCancel_Click(object sender, RoutedEventArgs e) => CloseDialog(DialogChoice.Cancel);
    private void DialogAlternate_Click(object sender, RoutedEventArgs e) => CloseDialog(DialogChoice.Alternate);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (StatusPill.IsChecked == true)
        {
            StatusPill.IsChecked = false;
            e.Handled = true;
            return;
        }
        if (dialog is null) return;
        // Escape dismisses: Cancel when there is one, otherwise the lone Close.
        CloseDialog(DialogCancel.Visibility == Visibility.Visible ? DialogChoice.Cancel : DialogChoice.Confirm);
        e.Handled = true;
    }

    private static void Animate(IAnimatable target, DependencyProperty property, double to, double seconds) =>
        target.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromSeconds(seconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });

    // ───────────────────────── Window frame ─────────────────────────

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximized();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximized() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void UpdateMaximizedLayout()
    {
        bool maximized = WindowState == WindowState.Maximized;
        // A maximized custom-chrome window hangs past the screen edge by its resize frame; pad it back in.
        double frame = SystemParameters.WindowResizeBorderThickness.Left + PaddedBorderDips();
        Root.Margin = maximized ? new Thickness(frame) : new Thickness(0);
        MaxButton.Content = maximized ? "\uE923" : "\uE922";
        MaxButton.ToolTip = maximized ? "Restore" : "Maximize";
        System.Windows.Automation.AutomationProperties.SetName(MaxButton, maximized ? "Restore" : "Maximize");
    }

    private double PaddedBorderDips()
    {
        double scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        return GetSystemMetrics(92 /* SM_CXPADDEDBORDER */) / scale;
    }

    private void InitializeWindowFrame()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        SetAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, 2 /* round */);
        ApplyFrameTheme(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        UpdateMaximizedLayout();
        PositionSystemPopup();
    }

    private static void ApplyFrameTheme(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        bool dark = App.Current.IsDark;
        // Dark or light system menu, and a window border that matches the palette (COLORREF 0x00BBGGRR).
        SetAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, dark ? 1 : 0);
        SetAttribute(hwnd, 34 /* DWMWA_BORDER_COLOR */, dark ? 0x00302C2C : 0x00D8D4D4);
    }

    private static void SetAttribute(IntPtr hwnd, int attribute, int value) =>
        _ = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    // Reporting the maximize button as HTMAXBUTTON lets Windows 11 show its Snap Layouts flyout on hover.
    private bool maxPressed;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SETTINGCHANGE = 0x001A, WM_NCHITTEST = 0x0084, WM_NCMOUSELEAVE = 0x02A2, WM_NCLBUTTONDOWN = 0x00A1, WM_NCLBUTTONUP = 0x00A2, HTMAXBUTTON = 9;
        switch (msg)
        {
            case WM_SETTINGCHANGE when lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet":
                // Windows switched between light and dark app mode.
                Dispatcher.BeginInvoke(App.Current.ApplyTheme);
                break;
            case WM_NCHITTEST:
                bool over = IsOverMaxButton(lParam);
                MaxButton.Tag = over ? "hover" : null;
                if (over)
                {
                    handled = true;
                    return HTMAXBUTTON;
                }
                break;
            case WM_NCMOUSELEAVE:
                MaxButton.Tag = null;
                maxPressed = false;
                break;
            case WM_NCLBUTTONDOWN when wParam.ToInt32() == HTMAXBUTTON:
                maxPressed = true;
                handled = true;
                break;
            case WM_NCLBUTTONUP when wParam.ToInt32() == HTMAXBUTTON:
                if (maxPressed) ToggleMaximized();
                maxPressed = false;
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    private bool IsOverMaxButton(IntPtr lParam)
    {
        if (!MaxButton.IsVisible || dialog is not null) return false;
        long value = lParam.ToInt64();
        var screen = new Point((short)(value & 0xFFFF), (short)((value >> 16) & 0xFFFF));
        try
        {
            Point local = MaxButton.PointFromScreen(screen);
            return local.X >= 0 && local.Y >= 0 && local.X < MaxButton.ActualWidth && local.Y < MaxButton.ActualHeight;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private static string AppVersionLabel()
    {
        string? version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(version)) return string.Empty;
        int plus = version.IndexOf('+');
        return "v" + (plus > 0 ? version[..plus] : version);
    }

    // ───────────────────────── Layout preview ─────────────────────────

#if DEBUG
    private static readonly string? PreviewMode = Environment.GetEnvironmentVariable("LILAC_UI_PREVIEW") is { Length: > 0 } mode ? mode : null;
#else
    private static readonly string? PreviewMode = null;
#endif

    private static bool IsPreview => PreviewMode is not null;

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
                Detail = degraded ? "Windows updated the Remote Desktop service since setup. Run Repair." : "Instances open on this PC only.",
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
                AgentControl: slot == 2)).ToArray());
    }

    private static async Task<HelperResult> PreviewAction()
    {
        await Task.Delay(2500);
        // In the "degraded" preview every action fails, to show the failure dialog.
        return new HelperResult(PreviewMode == "degraded" ? 1 : 0, PreviewSnapshot()!, PreviewMode == "degraded" ? @"C:\ProgramData\LilacInstances\Logs\setup-preview.log" : null);
    }
}
