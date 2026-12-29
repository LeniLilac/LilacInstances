using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using LilacInstances.Core;

namespace LilacInstances.Windows;

/// <summary>
/// Talks to LilacInstances.Control.exe inside an instance and starts it on demand. No UAC: the helper runs as the
/// instance account, signed in with the credential the owner already has. See docs/ARCHITECTURE.md, "Agent control".
/// </summary>
internal sealed class InstanceControlLauncher(LocalSessionPaths paths)
{
    private const string HelperName = "LilacInstances.Control.exe";
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    public async Task<ControlResponse> SendAsync(LocalInstanceProfile profile, IReadOnlyList<string[]> steps, CancellationToken cancellationToken)
    {
        if (!IsRunning(profile)) await StartAsync(profile, cancellationToken).ConfigureAwait(false);
        return await ExchangeAsync(profile, steps, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync(LocalInstanceProfile profile, CancellationToken cancellationToken)
    {
        if (IsRunning(profile)) await ExchangeAsync(profile, [[ControlProtocol.StopStep]], cancellationToken).ConfigureAwait(false);
    }

    private static bool IsRunning(LocalInstanceProfile profile) =>
        Directory.EnumerateFiles(@"\\.\pipe\").Any(path => path.EndsWith("\\" + ControlProtocol.PipeName(profile.Id), StringComparison.Ordinal));

    private static async Task<ControlResponse> ExchangeAsync(LocalInstanceProfile profile, IReadOnlyList<string[]> steps, CancellationToken cancellationToken)
    {
        await using NamedPipeClientStream pipe = new(".", ControlProtocol.PipeName(profile.Id), PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(ConnectTimeout, cancellationToken).ConfigureAwait(false);
        // Any local account could have created a pipe with this name first; only trust the instance's own.
        IdentityReference? server = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        if (server?.Value != profile.InstanceSid)
            throw new UnauthorizedAccessException($"The control pipe for {profile.Id} belongs to another account ({server?.Value}).");
        // Closing the pipe is also how the helper learns that the caller gave up, so it stops mid-run.
        await using CancellationTokenRegistration closing = cancellationToken.Register(pipe.Dispose);
        try
        {
            return await Task.Run(() =>
            {
                ControlProtocol.WriteRequest(pipe, steps);
                return ControlProtocol.ReadResponse(pipe);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested) { throw new OperationCanceledException(cancellationToken); }
    }

    private async Task StartAsync(LocalInstanceProfile profile, CancellationToken cancellationToken)
    {
        string helper = ExtractHelper();
        using WindowsIdentity owner = WindowsIdentity.GetCurrent();
        using Process process = Process.Start(new ProcessStartInfo(helper)
        {
            UserName = profile.AccountName,
            Domain = Environment.MachineName,
            PasswordInClearText = new InstanceCredentialManager().ReadPassword(paths.SecretCredentialTargetFor(profile)),
            LoadUserProfile = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(helper)!,
            ArgumentList = { "start", profile.Id, owner.User!.Value },
        }) ?? throw new InvalidOperationException("Windows did not start the control helper.");
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(StartTimeout);
        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"The control helper could not start inside {profile.Id}: {Marshal.GetPInvokeErrorMessage(process.ExitCode)} (0x{process.ExitCode:X8})");
    }

    /// <summary>The app's own folder may be private to the owner, so the helper runs from a shared, read-only copy.</summary>
    private string ExtractHelper()
    {
        using Stream resource = typeof(InstanceControlLauncher).Assembly.GetManifestResourceStream(HelperName)
            ?? throw new InvalidOperationException($"{HelperName} is missing from this build.");
        byte[] helper = new byte[resource.Length];
        resource.ReadExactly(helper);

        EnsureProtectedDirectory(new DirectoryInfo(paths.ControlRoot));
        string path = Path.Combine(paths.ControlRoot, Convert.ToHexString(SHA256.HashData(helper))[..16], HelperName);
        if (File.Exists(path)) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(temporary, helper);
        File.Move(temporary, path, overwrite: true);
        return path;
    }

    /// <summary>
    /// Everyone may create folders under %ProgramData%\LilacInstances, so an instance could plant this one.
    /// Create it locked down, and refuse one that somebody else made.
    /// </summary>
    internal static void EnsureProtectedDirectory(DirectoryInfo directory)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        if (!directory.Exists)
        {
            DirectorySecurity security = new();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            Allow(identity.User!, FileSystemRights.FullControl);
            Allow(admins, FileSystemRights.FullControl);
            Allow(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
            Allow(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute);
            directory.Create(security);
            directory.Refresh();

            void Allow(SecurityIdentifier account, FileSystemRights rights) => security.AddAccessRule(new FileSystemAccessRule(
                account, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }
        DirectorySecurity actual = directory.GetAccessControl();
        IdentityReference? owner = actual.GetOwner(typeof(SecurityIdentifier));
        if (!actual.AreAccessRulesProtected || !(identity.User!.Equals(owner) || admins.Equals(owner)))
            throw new UnauthorizedAccessException($"{directory.FullName} was not created by Lilac Instances. Delete it and try again.");
    }
}
