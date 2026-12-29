using LilacInstances.Core;

namespace LilacInstances.Windows;

/// <summary>
/// Every on-disk location and Credential Manager target the tool owns. Agents debugging an install
/// should start here: <c>lilac-instances paths</c> prints all of them.
/// </summary>
public sealed record LocalSessionPaths(
    string ProgramDataRoot,
    string InstallRoot,
    string SourcePayloadRoot,
    string InstalledPayloadRoot)
{
    public const string ProductName = "LilacInstances";

    public static LocalSessionPaths CreateDefault(string installRoot) => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductName),
        Path.GetFullPath(installRoot),
        Path.Combine(Path.GetFullPath(installRoot), "native", "termwrap", "v0.6"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ProductName, "termwrap", "v0.6"));

    /// <summary>Rollback journal (provisioning.json) and compatibility cache.</summary>
    public string SessionRoot => Path.Combine(ProgramDataRoot, "Session");
    public string LogsRoot => Path.Combine(ProgramDataRoot, "Logs");
    public string JournalPath => Path.Combine(SessionRoot, "provisioning.json");
    public string StatusPath => Path.Combine(ProgramDataRoot, "status.json");
    public string CompatibilityCachePath => Path.Combine(SessionRoot, "compatibility-cache.json");

    /// <summary>Copies of the agent-control helper that instance accounts can run but not change.</summary>
    public string ControlRoot => Path.Combine(ProgramDataRoot, "Control");

    /// <summary>Per-user (owner) app settings and generated .rdp files.</summary>
    public static string UserRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductName);
    public static string RdpRoot => Path.Combine(UserRoot, "rdp");
    public static string UserSettingsPath => Path.Combine(UserRoot, "settings.json");

    public string SourcePayloadManifestPath => Path.Combine(SourcePayloadRoot, "payload.json");
    public string SourceTermWrapPath => Path.Combine(SourcePayloadRoot, "x64", "TermWrap.dll");

    /// <summary>The copy TermService actually loads. Lives under Program Files so only admins can replace it.</summary>
    public string TermWrapPath => Path.Combine(InstalledPayloadRoot, "x64", "TermWrap.dll");
    public string SetupHelperPath => Path.Combine(InstallRoot, "LilacInstances.Setup.exe");

    public string CredentialTargetFor(LocalInstanceProfile profile) => $"TERMSRV/{profile.LoopbackAddress}";
    public string SecretCredentialTargetFor(LocalInstanceProfile profile) =>
        $"{ProductName}/InstanceSecret/{ValidateProfileId(profile.Id)}";

    private static string ValidateProfileId(string profileId)
    {
        if (!LocalSessionSetupVerbPolicy.IsProfileId(profileId))
            throw new ArgumentException("Instance identifier is invalid.", nameof(profileId));
        return profileId;
    }
}
