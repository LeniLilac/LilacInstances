using System.Diagnostics;
using System.Text;
using LilacInstances.Core;

namespace LilacInstances.Windows;

public sealed record InstanceProfileStatus(
    LocalInstanceProfile Profile,
    InstanceSessionObservation Session,
    InstanceDisplaySize DisplaySize,
    bool AgentControl);

public sealed record InstanceManagerSnapshot(
    LocalSessionStatus Status,
    IReadOnlyList<InstanceProfileStatus> Profiles);

public sealed record InstanceDisplaySize(int Width, int Height)
{
    public static InstanceDisplaySize Default { get; } = new(1920, 1080);

    public static IReadOnlyList<InstanceDisplaySize> Presets { get; } =
    [
        new(1920, 1080),
        new(1600, 900),
        new(1366, 768),
        new(1280, 720),
        new(2560, 1440),
    ];

    public override string ToString() => $"{Width} x {Height}";

    public bool IsValid => Width is >= 640 and <= 7680 && Height is >= 480 and <= 4320;
}

/// <summary>Per-owner preferences (not machine state). Stored in %LOCALAPPDATA%\LilacInstances\settings.json.</summary>
public sealed record InstanceUserSettings
{
    public Dictionary<string, InstanceDisplaySize> DisplaySizes { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Instances whose screen agents may see and control. Off unless the owner turns it on.</summary>
    public HashSet<string> AgentControl { get; init; } = new(StringComparer.Ordinal);

    public InstanceDisplaySize SizeFor(string profileId) =>
        DisplaySizes.TryGetValue(profileId, out InstanceDisplaySize? size) && size.IsValid ? size : InstanceDisplaySize.Default;

    public static async Task<InstanceUserSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        try { return await AtomicJsonFile.ReadAsync<InstanceUserSettings>(LocalSessionPaths.UserSettingsPath, cancellationToken).ConfigureAwait(false) ?? new(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return new(); }
    }

    public Task SaveAsync(CancellationToken cancellationToken = default) =>
        AtomicJsonFile.WriteAsync(LocalSessionPaths.UserSettingsPath, this, cancellationToken);
}

/// <summary>
/// Non-elevated façade shared by the desktop app and the CLI. Reads state, launches the elevated
/// setup helper for changes, and opens instance viewports with mstsc.
/// </summary>
public sealed class InstanceManagerClient(LocalSessionPaths paths)
{
    public const string SetupProcessName = "LilacInstances.Setup";

    public LocalSessionPaths Paths { get; } = paths;

    public static InstanceManagerClient CreateDefault() => new(LocalSessionPaths.CreateDefault(AppContext.BaseDirectory));

    public async Task<InstanceManagerSnapshot> GetSnapshotAsync(bool probeHealth = true, CancellationToken cancellationToken = default)
    {
        LocalSessionStatus status = await new LocalSessionStatusStore(Paths).ReadAsync(cancellationToken).ConfigureAwait(false);
        status = LocalSessionValidation.ReconcileInterruptedOperation(status, File.Exists(Paths.JournalPath), IsSetupHelperRunning());
        LocalSessionProvisioningManifest? manifest = null;
        try { manifest = await new ProvisioningJournalStore(Paths).ReadAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            status = status with
            {
                State = LocalSessionState.RecoveryRequired,
                StatusCode = "journal-unreadable",
                Detail = "The provisioning journal could not be read. Run Repair.",
                Problems = [exception.Message],
            };
        }

        if (probeHealth && status.State is LocalSessionState.Ready or LocalSessionState.Degraded && manifest is not null)
        {
            LocalSessionCompatibilityResult compatibility = await new LocalSessionCompatibilityProbe(Paths)
                .ProbeAsync(LocalSessionProbePurpose.Health, cancellationToken).ConfigureAwait(false);
            if (!compatibility.IsCompatible)
            {
                bool ownershipConflict = RemoteDesktopOwnershipPolicy.IsOwnershipConflict(compatibility.Problems);
                status = status with
                {
                    State = LocalSessionState.Degraded,
                    StatusCode = ownershipConflict ? "rdp-ownership-conflict" : "native-compatibility-changed",
                    Detail = ownershipConflict
                        ? "Another tool changed the RDP configuration. It will not be overwritten."
                        : "Windows or the TermWrap payload changed. Run Repair.",
                    CompatibilityPassed = false,
                    Problems = compatibility.Problems,
                };
            }
        }

        InstanceUserSettings settings = await InstanceUserSettings.LoadAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<LocalInstanceProfile> profiles = manifest?.InstanceProfiles ?? [];
        return new InstanceManagerSnapshot(
            status,
            profiles.Select(profile => new InstanceProfileStatus(
                profile,
                InstanceSessionManager.Inspect(profile.AccountName),
                settings.SizeFor(profile.Id),
                settings.AgentControl.Contains(profile.Id))).ToArray());
    }

    public Task<HelperResult> InstallAsync(CancellationToken cancellationToken = default) => RunHelperAsync(["install"], cancellationToken);
    public Task<HelperResult> RepairAsync(CancellationToken cancellationToken = default) => RunHelperAsync(["repair"], cancellationToken);
    public Task<HelperResult> RemoveAllAsync(CancellationToken cancellationToken = default) => RemoveAndForgetAsync(["remove"], cancellationToken);
    public Task<HelperResult> AddAsync(CancellationToken cancellationToken = default) => RunHelperAsync(["add"], cancellationToken);
    public Task<HelperResult> RemoveAsync(string profileId, CancellationToken cancellationToken = default) => RemoveAndForgetAsync(["remove-profile", profileId], cancellationToken);
    public Task<HelperResult> SignOutAsync(string profileId, CancellationToken cancellationToken = default) => RunHelperAsync(["signout-profile", profileId], cancellationToken);

    public async Task OpenAsync(string profileId, CancellationToken cancellationToken = default)
    {
        InstanceManagerSnapshot snapshot = await GetSnapshotAsync(probeHealth: true, cancellationToken).ConfigureAwait(false);
        if (!snapshot.Status.CanOpenInteractiveSession)
            throw new InvalidOperationException(snapshot.Status.Problems.FirstOrDefault() ?? snapshot.Status.Detail);
        InstanceProfileStatus entry = snapshot.Profiles.SingleOrDefault(item => item.Profile.Id == profileId)
            ?? throw new InvalidOperationException($"No instance named {profileId} is configured.");
        RefreshRdpCredential(entry.Profile);
        _ = Process.Start(new ProcessStartInfo("mstsc.exe", $"\"{WriteRdpProfile(entry.Profile, entry.DisplaySize)}\"") { UseShellExecute = true })
            ?? throw new InvalidOperationException("Windows did not start mstsc.");
    }

    /// <summary>Lets agents see and control one instance's screen, or stops them.</summary>
    public async Task SetAgentControlAsync(string profileId, bool allowed, CancellationToken cancellationToken = default)
    {
        InstanceUserSettings settings = await InstanceUserSettings.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (allowed ? settings.AgentControl.Add(profileId) : settings.AgentControl.Remove(profileId))
            await settings.SaveAsync(cancellationToken).ConfigureAwait(false);
        if (allowed) return;
        InstanceManagerSnapshot snapshot = await GetSnapshotAsync(probeHealth: false, cancellationToken).ConfigureAwait(false);
        if (snapshot.Profiles.SingleOrDefault(item => item.Profile.Id == profileId) is { } entry)
            await new InstanceControlLauncher(Paths).StopAsync(entry.Profile, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs steps from <see cref="ControlScript"/> inside an instance, without touching the owner's own desktop.</summary>
    public async Task<ControlResponse> ControlAsync(string profileId, IReadOnlyList<string[]> steps, CancellationToken cancellationToken = default)
    {
        InstanceProfileStatus entry = await RequireAgentControlAsync(profileId, cancellationToken).ConfigureAwait(false);
        if (entry.Session.State != InstanceSessionConnectionState.Active)
            throw new InvalidOperationException($"{profileId} isn't open. Open its window first; Windows only draws an instance while its window is open.");
        return await new InstanceControlLauncher(Paths).SendAsync(entry.Profile, steps, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The instance, or an error that tells an agent to ask the owner for permission.</summary>
    public async Task<InstanceProfileStatus> RequireAgentControlAsync(string profileId, CancellationToken cancellationToken = default)
    {
        InstanceManagerSnapshot snapshot = await GetSnapshotAsync(probeHealth: false, cancellationToken).ConfigureAwait(false);
        InstanceProfileStatus entry = snapshot.Profiles.SingleOrDefault(item => item.Profile.Id == profileId)
            ?? throw new InvalidOperationException($"No instance named {profileId} is configured.");
        return entry.AgentControl ? entry : throw new InvalidOperationException(
            $"Agent control is off for {profileId}. Only the user can allow it, on the Agent control page of the Lilac Instances app.");
    }

    public static async Task SetDisplaySizeAsync(string profileId, InstanceDisplaySize size, CancellationToken cancellationToken = default)
    {
        if (!size.IsValid) throw new ArgumentOutOfRangeException(nameof(size), "Display size is out of range.");
        InstanceUserSettings settings = await InstanceUserSettings.LoadAsync(cancellationToken).ConfigureAwait(false);
        settings.DisplaySizes[profileId] = size;
        await settings.SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The .rdp file contains no password; mstsc picks the password up from the TERMSRV/&lt;ip&gt; credential.
    /// Clipboard and device redirection are off so instances stay separate from the main desktop.
    /// </summary>
    public static string CreateRdpProfileContent(LocalInstanceProfile profile, InstanceDisplaySize size)
    {
        ValidateRdpProfile(profile);
        return string.Join(Environment.NewLine,
        [
            "screen mode id:i:1",
            "use multimon:i:0",
            "session bpp:i:32",
            $"desktopwidth:i:{size.Width}",
            $"desktopheight:i:{size.Height}",
            "smart sizing:i:1",
            "dynamic resolution:i:0",
            $"full address:s:{profile.LoopbackAddress}:{TermServiceConfigurationManager.LocalPort}",
            $"username:s:{Environment.MachineName}\\{profile.AccountName}",
            "authentication level:i:0",
            "enablecredsspsupport:i:1",
            "prompt for credentials:i:0",
            "redirectclipboard:i:0",
            "redirectprinters:i:0",
            "redirectcomports:i:0",
            "redirectsmartcards:i:0",
            "redirectwebauthn:i:0",
            "devicestoredirect:s:",
            "drivestoredirect:s:",
            // Audio plays through the RDP window with RDP's own defaults. Tested on Windows 11 26300:
            // - audiomode:i:1 (straight to this PC's device) stalls that device for every session until
            //   Windows Audio restarts.
            // - audioqualitymode:i:2 plus a fixed LAN profile made audio captured inside the instance
            //   (Discord streaming) lag behind the video.
            "audiomode:i:0",
            "autoreconnection enabled:i:1",
        ]) + Environment.NewLine;
    }

    public static string RdpProfilePath(LocalInstanceProfile profile) => Path.Combine(LocalSessionPaths.RdpRoot, $"{profile.Id}.rdp");

    public static bool IsSetupHelperRunning()
    {
        Process[] processes = Process.GetProcessesByName(SetupProcessName);
        try { return processes.Length > 0; }
        finally { foreach (Process process in processes) process.Dispose(); }
    }

    public async Task<HelperResult> RunHelperAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        if (!LocalSessionSetupVerbPolicy.AreArgumentsAllowed(arguments))
            throw new ArgumentException("Unsupported setup helper arguments.", nameof(arguments));
        if (!File.Exists(Paths.SetupHelperPath))
            throw new FileNotFoundException("The setup helper is missing next to the app.", Paths.SetupHelperPath);
        string? previousLog = LatestSetupLog(Paths);
        using Process process = Process.Start(new ProcessStartInfo(Paths.SetupHelperPath)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Paths.InstallRoot,
            Arguments = string.Join(' ', arguments),
        }) ?? throw new InvalidOperationException("Windows did not start the setup helper.");
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        InstanceManagerSnapshot snapshot = await GetSnapshotAsync(probeHealth: false, cancellationToken).ConfigureAwait(false);
        string? log = LatestSetupLog(Paths);
        return new HelperResult(process.ExitCode, snapshot, log == previousLog ? null : log);
    }

    /// <summary>A later instance reusing the same id must not inherit permission for agents to control it.</summary>
    private async Task<HelperResult> RemoveAndForgetAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        HelperResult result = await RunHelperAsync(arguments, cancellationToken).ConfigureAwait(false);
        InstanceUserSettings settings = await InstanceUserSettings.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (settings.AgentControl.RemoveWhere(id => result.Snapshot.Profiles.All(item => item.Profile.Id != id)) > 0)
            await settings.SaveAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    public static string? LatestSetupLog(LocalSessionPaths paths)
    {
        try
        {
            return Directory.Exists(paths.LogsRoot)
                ? new DirectoryInfo(paths.LogsRoot).GetFiles("setup-*.log").OrderByDescending(file => file.Name).FirstOrDefault()?.FullName
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
    }

    private void RefreshRdpCredential(LocalInstanceProfile profile)
    {
        InstanceCredentialManager credentials = new();
        string password;
        try { password = credentials.ReadPassword(Paths.SecretCredentialTargetFor(profile)); }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidDataException)
        {
            throw new InvalidOperationException($"The saved credential for {profile.DisplayName} is missing. Run Repair once.", exception);
        }
        string qualified = LocalInstanceProfileProvisioner.QualifyLocalAccount(profile.AccountName);
        credentials.DeleteRdp(Paths.CredentialTargetFor(profile));
        credentials.WriteRdp(Paths.CredentialTargetFor(profile), qualified, password);
    }

    private static string WriteRdpProfile(LocalInstanceProfile profile, InstanceDisplaySize size)
    {
        Directory.CreateDirectory(LocalSessionPaths.RdpRoot);
        string path = RdpProfilePath(profile);
        string temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, CreateRdpProfileContent(profile, size), Encoding.Unicode);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        return path;
    }

    private static void ValidateRdpProfile(LocalInstanceProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!LocalSessionSetupVerbPolicy.IsProfileId(profile.Id)
            || !profile.LoopbackAddress.StartsWith("127.0.0.", StringComparison.Ordinal)
            || !int.TryParse(profile.LoopbackAddress[8..], out int host)
            || host is < 2 or > LocalSessionSetupVerbPolicy.MaxInstances + 1)
        {
            throw new InvalidDataException("The instance RDP profile is invalid.");
        }
    }
}

/// <summary>Outcome of one elevated helper run. <see cref="LogPath"/> is that run's log, if one was written.</summary>
public sealed record HelperResult(int ExitCode, InstanceManagerSnapshot Snapshot, string? LogPath)
{
    public bool Succeeded => ExitCode == 0;

    public string FailureDetail => Snapshot.Status.Problems.FirstOrDefault() ?? ExitCode switch
    {
        64 => "The setup helper rejected its arguments.",
        _ => Snapshot.Status.Detail,
    };
}
