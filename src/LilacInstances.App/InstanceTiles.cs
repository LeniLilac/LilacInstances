using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using LilacInstances.Windows;

namespace LilacInstances.App;

/// <summary>One instance card in the grid.</summary>
public sealed class InstanceTile : INotifyPropertyChanged
{
    // Each slot gets its own wallpaper-style gradient so instances are easy to tell apart at a glance.
    private static readonly (Color From, Color To)[] Wallpapers =
    [
        (Rgb(0xB79CFF), Rgb(0x5B36D6)), // lilac
        (Rgb(0xFFA8D2), Rgb(0xC9407F)), // rose
        (Rgb(0x6EECD6), Rgb(0x167F8C)), // teal
        (Rgb(0xFFD38A), Rgb(0xD9692E)), // amber
        (Rgb(0x9CC8FF), Rgb(0x3557D6)), // sky
        (Rgb(0xB3F2A0), Rgb(0x2E8F62)), // mint
        (Rgb(0xFFA9A0), Rgb(0xC9404F)), // coral
        (Rgb(0xB2B9FF), Rgb(0x4A3FC4)), // indigo
    ];

    private readonly InstanceProfileStatus entry;
    private InstanceDisplaySize selectedSize;

    public InstanceTile(InstanceProfileStatus entry, bool canOpen)
    {
        this.entry = entry;
        selectedSize = entry.DisplaySize;
        SizeOptions = InstanceDisplaySize.Presets.Contains(entry.DisplaySize)
            ? InstanceDisplaySize.Presets
            : [.. InstanceDisplaySize.Presets, entry.DisplaySize];
        CanOpen = canOpen;

        (Color from, Color to) = Wallpapers[(Math.Max(1, Slot) - 1) % Wallpapers.Length];
        var wallpaper = new LinearGradientBrush(from, to, new Point(0, 0), new Point(1, 1));
        wallpaper.Freeze();
        Wallpaper = wallpaper;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => entry.Profile.Id;
    public string Title => entry.Profile.DisplayName;
    public int Slot => entry.Profile.Slot;
    public string AccountName => entry.Profile.AccountName;
    public string Address => entry.Profile.LoopbackAddress;
    public bool CanOpen { get; }
    public bool IsSignedIn => entry.Session.State is InstanceSessionConnectionState.Active or InstanceSessionConnectionState.Disconnected;
    public bool IsSignedOut => !IsSignedIn;
    public bool AgentControl => entry.AgentControl;
    public string AgentControlAction => AgentControl ? "Stop agent control" : "Allow agent control…";
    public Brush Wallpaper { get; }
    public IReadOnlyList<InstanceDisplaySize> SizeOptions { get; }

    public string StateText => entry.Session.State switch
    {
        InstanceSessionConnectionState.Active => "Connected",
        InstanceSessionConnectionState.Disconnected => "In background",
        InstanceSessionConnectionState.SignedOut => "Signed out",
        _ => "Unknown",
    };

    public string StateHint => entry.Session.State switch
    {
        InstanceSessionConnectionState.Active => "Its window is open right now.",
        InstanceSessionConnectionState.Disconnected => "Signed in with its window closed. Apps inside keep running; Open reconnects.",
        InstanceSessionConnectionState.SignedOut => "Not signed in. Open signs in and starts a fresh desktop.",
        _ => "Session state could not be read.",
    };

    // The state pill always sits on dark glass over the wallpaper, so its dot uses fixed bright colours in both themes.
    public Brush StateBrush => entry.Session.State switch
    {
        InstanceSessionConnectionState.Active => ActiveDot,
        InstanceSessionConnectionState.Disconnected => BackgroundDot,
        _ => SignedOutDot,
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

    private static readonly Brush ActiveDot = Frozen(Rgb(0x3DD68C));
    private static readonly Brush BackgroundDot = Frozen(Rgb(0xF5B544));
    private static readonly Brush SignedOutDot = Frozen(Rgb(0xA1A1AB));

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>The trailing "New instance" placeholder in the grid.</summary>
public sealed class AddInstanceTile(int used, int max, bool canAdd, string hint)
{
    public string Usage { get; } = $"{used} of {max} used";
    public bool CanAdd { get; } = canAdd;
    public string Hint { get; } = hint;
}
