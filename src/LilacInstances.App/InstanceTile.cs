using System.ComponentModel;
using LilacInstances.Windows;

namespace LilacInstances.App;

/// <summary>
/// One instance as the Instances and Agent control pages show it. Refreshes update it in place,
/// so an expanded card or an open size list survives them.
/// </summary>
public sealed class InstanceTile(InstanceProfileStatus entry, bool canOpen, Action<string, InstanceDisplaySize> saveSize) : INotifyPropertyChanged
{
    private bool isExpanded;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => entry.Profile.Id;
    public string Title => entry.Profile.DisplayName;
    public string Account => $"{entry.Profile.AccountName} at {entry.Profile.LoopbackAddress}";
    public bool CanOpen => canOpen;
    public bool AgentControl => entry.AgentControl;
    public bool IsSignedIn => entry.Session.State is InstanceSessionConnectionState.Active or InstanceSessionConnectionState.Disconnected;

    /// <summary>Running with its window closed: the desktop the owner most likely wants back.</summary>
    public bool IsWaiting => entry.Session.State is InstanceSessionConnectionState.Disconnected;

    public string State => entry.Session.State switch
    {
        InstanceSessionConnectionState.Active => "Window open",
        InstanceSessionConnectionState.Disconnected => "Running, window closed",
        InstanceSessionConnectionState.SignedOut => "Signed out",
        _ => "State unknown",
    };

    public IReadOnlyList<InstanceDisplaySize> SizeOptions => InstanceDisplaySize.Presets.Contains(entry.DisplaySize)
        ? InstanceDisplaySize.Presets
        : [.. InstanceDisplaySize.Presets, entry.DisplaySize];

    public InstanceDisplaySize SelectedSize
    {
        get => entry.DisplaySize;
        set
        {
            if (value is null || value == entry.DisplaySize) return;
            entry = entry with { DisplaySize = value };
            saveSize(Id, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedSize)));
        }
    }

    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (value == isExpanded) return;
            isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    public void Update(InstanceProfileStatus newEntry, bool newCanOpen)
    {
        if (newEntry == entry && newCanOpen == canOpen) return;
        entry = newEntry;
        canOpen = newCanOpen;
        Invalidate();
    }

    /// <summary>What screen readers call the card.</summary>
    public override string ToString() => $"{Title}, {State}";

    /// <summary>Makes every control read its value again, for example after the owner cancels a switch.</summary>
    public void Invalidate() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
