using System.Net.Sockets;
using System.Runtime.InteropServices;
using LilacInstances.Core;
using Microsoft.Win32;

namespace LilacInstances.Windows;

public sealed record DoctorCheck(string Name, string Result, string Detail)
{
    public const string Pass = "pass";
    public const string Warn = "warn";
    public const string Fail = "fail";
    public const string Info = "info";
}

public sealed record DoctorInstance(
    string Id,
    string AccountName,
    string LoopbackAddress,
    bool AccountExists,
    bool RdpCredentialSaved,
    bool SecretCredentialSaved,
    string Session,
    bool ListenerReachable,
    string? ProfilePath);

public sealed record DoctorReport
{
    public string AppVersion { get; init; } = string.Empty;
    public string Machine { get; init; } = Environment.MachineName;
    public string OsVersion { get; init; } = Environment.OSVersion.VersionString;
    public string Architecture { get; init; } = RuntimeInformation.OSArchitecture.ToString();
    public bool Elevated { get; init; }
    public LocalSessionStatus Status { get; init; } = new();
    public IReadOnlyList<string> CompletedSteps { get; init; } = [];
    public IReadOnlyList<DoctorInstance> Instances { get; init; } = [];
    public IReadOnlyList<DoctorCheck> Checks { get; init; } = [];
    public Dictionary<string, string> Paths { get; init; } = [];
    public string? LatestSetupLog { get; init; }
    public IReadOnlyList<string> LatestSetupLogTail { get; init; } = [];
}

/// <summary>
/// Read-only health report covering every moving part (registry, TermService, payload, firewall,
/// listener, accounts, credentials, sessions, logs). Safe to run any time; changes nothing.
/// </summary>
public sealed class InstanceDoctor(LocalSessionPaths paths)
{
    public async Task<DoctorReport> RunAsync(CancellationToken cancellationToken = default)
    {
        List<DoctorCheck> checks = [];
        InstanceManagerClient client = new(paths);
        InstanceManagerSnapshot snapshot = await client.GetSnapshotAsync(probeHealth: false, cancellationToken).ConfigureAwait(false);
        LocalSessionProvisioningManifest? manifest = null;
        try { manifest = await new ProvisioningJournalStore(paths).ReadAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) { checks.Add(new("journal", DoctorCheck.Fail, exception.Message)); }
        bool provisioned = manifest is not null;
        checks.Add(new("journal", provisioned ? DoctorCheck.Pass : DoctorCheck.Info, provisioned ? paths.JournalPath : "Not set up (no provisioning.json)."));
        checks.Add(new("setup-helper-present", File.Exists(paths.SetupHelperPath) ? DoctorCheck.Pass : DoctorCheck.Fail, paths.SetupHelperPath));
        checks.Add(new("setup-helper-running", InstanceManagerClient.IsSetupHelperRunning() ? DoctorCheck.Warn : DoctorCheck.Pass,
            InstanceManagerClient.IsSetupHelperRunning() ? "A setup helper is running right now; status may be mid-change." : "No helper running."));

        await AddPayloadCheckAsync(checks, "payload-bundled", paths.SourcePayloadRoot, required: true, cancellationToken).ConfigureAwait(false);
        await AddPayloadCheckAsync(checks, "payload-installed", paths.InstalledPayloadRoot, required: provisioned, cancellationToken).ConfigureAwait(false);

        AddRegistryChecks(checks, provisioned);
        checks.Add(TermServiceCheck(provisioned));

        try
        {
            LocalSessionCompatibilityResult compatibility = await new LocalSessionCompatibilityProbe(paths)
                .ProbeAsync(provisioned ? LocalSessionProbePurpose.Health : LocalSessionProbePurpose.Install, cancellationToken).ConfigureAwait(false);
            checks.Add(new("compatibility", compatibility.IsCompatible ? DoctorCheck.Pass : DoctorCheck.Fail,
                compatibility.IsCompatible
                    ? $"TermWrap patches found for termsrv.dll {compatibility.TermServiceSha256[..12]} (cached={compatibility.UsedCachedEvidence})"
                    : string.Join(" | ", compatibility.Problems)));
            foreach (string advisory in compatibility.Evidence?.AdvisoryDiagnostics ?? [])
                checks.Add(new("compatibility-advisory", DoctorCheck.Info, advisory));
        }
        catch (Exception exception) { checks.Add(new("compatibility", DoctorCheck.Fail, exception.ToString())); }

        FirewallIsolationVerification firewall;
        try { firewall = FirewallIsolationManager.InspectIsolationRules(); }
        catch (Exception exception) { firewall = new(false, exception.Message); }
        checks.Add(new("firewall-rules", firewall.Passed ? DoctorCheck.Pass : provisioned ? DoctorCheck.Fail : DoctorCheck.Info,
            firewall.Passed ? "Loopback-only block rules present." : provisioned ? firewall.Problem : "Not installed (expected before setup)."));

        InstanceCredentialManager credentials = new();
        InstanceAccountManager accounts = new();
        List<DoctorInstance> instances = [];
        foreach (InstanceProfileStatus entry in snapshot.Profiles)
        {
            LocalInstanceProfile profile = entry.Profile;
            bool reachable = await CanConnectAsync(profile.LoopbackAddress, TermServiceConfigurationManager.LocalPort, cancellationToken).ConfigureAwait(false);
            DoctorInstance instance = new(
                profile.Id,
                profile.AccountName,
                profile.LoopbackAddress,
                SafeBool(() => accounts.Exists(profile.AccountName)),
                SafeBool(() => credentials.ExistsRdp(paths.CredentialTargetFor(profile))),
                SafeBool(() => credentials.ExistsSecret(paths.SecretCredentialTargetFor(profile))),
                entry.Session.State.ToString(),
                reachable,
                LocalInstanceProfileProvisioner.GetWindowsProfilePath(profile.InstanceSid));
            instances.Add(instance);
            List<string> problems = [];
            if (!instance.AccountExists) problems.Add("Windows account is missing");
            if (!instance.SecretCredentialSaved) problems.Add("saved secret is missing (Repair rewrites it)");
            if (!instance.ListenerReachable) problems.Add($"nothing answers on {profile.LoopbackAddress}:{TermServiceConfigurationManager.LocalPort}");
            checks.Add(new($"instance:{profile.Id}", problems.Count == 0 ? DoctorCheck.Pass : DoctorCheck.Fail,
                problems.Count == 0 ? $"{profile.AccountName} ok, session {instance.Session}" : string.Join("; ", problems)));
        }

        string? log = InstanceManagerClient.LatestSetupLog(paths);
        return new DoctorReport
        {
            AppVersion = typeof(InstanceDoctor).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
            Elevated = IsElevated(),
            Status = snapshot.Status,
            CompletedSteps = manifest?.CompletedSteps ?? [],
            Instances = instances,
            Checks = checks,
            Paths = PathMap(paths),
            LatestSetupLog = log,
            LatestSetupLogTail = log is null ? [] : Tail(log, 40),
        };
    }

    public static Dictionary<string, string> PathMap(LocalSessionPaths paths) => new(StringComparer.Ordinal)
    {
        ["install_root"] = paths.InstallRoot,
        ["setup_helper"] = paths.SetupHelperPath,
        ["program_data"] = paths.ProgramDataRoot,
        ["status"] = paths.StatusPath,
        ["journal"] = paths.JournalPath,
        ["compatibility_cache"] = paths.CompatibilityCachePath,
        ["logs"] = paths.LogsRoot,
        ["payload_bundled"] = paths.SourcePayloadRoot,
        ["payload_installed"] = paths.InstalledPayloadRoot,
        ["termwrap_loaded_by_termservice"] = paths.TermWrapPath,
        ["control_helper"] = paths.ControlRoot,
        ["user_settings"] = LocalSessionPaths.UserSettingsPath,
        ["rdp_files"] = LocalSessionPaths.RdpRoot,
    };

    private void AddRegistryChecks(List<DoctorCheck> checks, bool provisioned)
    {
        IReadOnlyList<RegistryMutation> mutations = new TermServiceConfigurationManager(paths).GetMutations();
        foreach (RegistryMutation mutation in mutations)
        {
            object? actual;
            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(mutation.SubKey, writable: false);
                actual = key?.GetValue(mutation.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            }
            catch (Exception exception) { actual = $"<unreadable: {exception.Message}>"; }
            bool matches = string.Equals(Convert.ToString(actual, System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToString(mutation.Value, System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
            string result = matches ? DoctorCheck.Pass : provisioned ? DoctorCheck.Fail : DoctorCheck.Info;
            checks.Add(new($"registry:{mutation.ValueName}", result,
                $"HKLM\\{mutation.SubKey}\\{mutation.ValueName} = {actual ?? "<missing>"} (managed value {mutation.Value})"));
        }
    }

    private static DoctorCheck TermServiceCheck(bool provisioned)
    {
        try
        {
            using System.ServiceProcess.ServiceController service = new("TermService");
            return new("termservice", service.Status == System.ServiceProcess.ServiceControllerStatus.Running ? DoctorCheck.Pass : provisioned ? DoctorCheck.Fail : DoctorCheck.Info,
                $"TermService is {service.Status}.");
        }
        catch (Exception exception) { return new("termservice", DoctorCheck.Warn, exception.Message); }
    }

    private static async Task AddPayloadCheckAsync(List<DoctorCheck> checks, string name, string root, bool required, CancellationToken cancellationToken)
    {
        NativePayloadVerification verification = await new NativePayloadVerifier(root).VerifyAsync(cancellationToken).ConfigureAwait(false);
        checks.Add(new(name, verification.IsValid ? DoctorCheck.Pass : required ? DoctorCheck.Fail : DoctorCheck.Info,
            verification.IsValid ? $"TermWrap {verification.Version} hashes match at {root}" : $"{root}: {string.Join(" ", verification.Errors)}"));
    }

    private static async Task<bool> CanConnectAsync(string address, int port, CancellationToken cancellationToken)
    {
        using TcpClient client = new();
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try { await client.ConnectAsync(address, port, timeout.Token).ConfigureAwait(false); return true; }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException) { return false; }
    }

    private static bool SafeBool(Func<bool> probe)
    {
        try { return probe(); }
        catch { return false; }
    }

    private static bool IsElevated()
    {
        using System.Security.Principal.WindowsIdentity identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    private static IReadOnlyList<string> Tail(string path, int lines)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new(stream);
            Queue<string> tail = new();
            while (reader.ReadLine() is { } line)
            {
                tail.Enqueue(line);
                if (tail.Count > lines) tail.Dequeue();
            }
            return [.. tail];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return [$"<unreadable: {exception.Message}>"]; }
    }
}
