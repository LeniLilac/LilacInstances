namespace LilacInstances.Core;

public sealed record InstanceRegistryRule(
    string RelativeKey,
    string ValueName,
    string ValueKind,
    string EncodedValue,
    bool DeleteWhenPresent = false);

/// <summary>
/// HKCU tweaks applied to every instance account (never to the owner): quiet notifications,
/// no consumer content, black desktop with hidden icons, no first-run privacy/Edge pages.
/// The setup helper writes them straight into the instance's loaded registry hive.
/// </summary>
public sealed record InstanceProfilePolicy
{
    public const string CurrentVersion = "1.0.0";

    public string Version { get; init; } = CurrentVersion;
    public IReadOnlyList<InstanceRegistryRule> RegistryRules { get; init; } = DefaultRegistryRules;

    public static IReadOnlyList<InstanceRegistryRule> DefaultRegistryRules { get; } =
    [
        Dword(@"Software\Microsoft\Windows\CurrentVersion\PushNotifications", "ToastEnabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings", "NOC_GLOBAL_SETTING_TOASTS_ENABLED", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "ContentDeliveryAllowed", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "OemPreInstalledAppsEnabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "PreInstalledAppsEnabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "PreInstalledAppsEverEnabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SilentInstalledAppsEnabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SoftLandingEnabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "RotatingLockScreenEnabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "RotatingLockScreenOverlayEnabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-310093Enabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338387Enabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338388Enabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338389Enabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338393Enabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-353694Enabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-353696Enabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SystemPaneSuggestionsEnabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowSyncProviderNotifications", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideIcons", 1),
        String(@"Control Panel\Desktop", "Wallpaper", string.Empty),
        String(@"Control Panel\Desktop", "WallpaperStyle", "0"),
        String(@"Control Panel\Desktop", "TileWallpaper", "0"),
        String(@"Control Panel\Colors", "Background", "0 0 0"),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0),
        Dword(@"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0),
        Dword(@"Software\Policies\Microsoft\Windows\OOBE", "DisablePrivacyExperience", 1),
        Dword(@"Software\Policies\Microsoft\Edge", "HideFirstRunExperience", 1),
        Delete(@"Software\Microsoft\Windows\CurrentVersion\Run", "OneDrive"),
        Delete(@"Software\Microsoft\Windows\CurrentVersion\Run", "MSTeams"),
        Delete(@"Software\Microsoft\Windows\CurrentVersion\Run", "com.squirrel.Teams.Teams"),
    ];

    private static InstanceRegistryRule Dword(string key, string name, int value) =>
        new(key, name, "DWord", value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static InstanceRegistryRule String(string key, string name, string value) =>
        new(key, name, "String", value);

    private static InstanceRegistryRule Delete(string key, string name) =>
        new(key, name, "String", string.Empty, DeleteWhenPresent: true);
}
