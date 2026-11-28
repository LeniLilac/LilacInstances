using LilacInstances.Core;
using LilacInstances.Windows;

namespace LilacInstances.Setup;

/// <summary>
/// The only elevated component. Accepts a fixed allowlist of verbs (see LocalSessionSetupVerbPolicy),
/// writes status.json + the rollback journal, and logs each run to %ProgramData%\LilacInstances\Logs.
/// Exit codes: 0 ok, 1 failed (see status.json / log), 64 bad arguments.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (!LocalSessionSetupVerbPolicy.AreArgumentsAllowed(args)) return 64;
        LocalSessionPaths paths = LocalSessionPaths.CreateDefault(AppContext.BaseDirectory);
        SetupLog log = new(paths, args[0]);
        LocalSessionProvisioner provisioner = new(paths, log);
        LocalInstanceProfileManager profiles = new(paths, log);
        CancellationToken cancellationToken = CancellationToken.None;
        try
        {
            switch (args[0])
            {
                case "install": provisioner.InstallOrRepairAsync(BuildVersion(), repair: false, cancellationToken).GetAwaiter().GetResult(); break;
                case "repair": provisioner.InstallOrRepairAsync(BuildVersion(), repair: true, cancellationToken).GetAwaiter().GetResult(); break;
                case "remove": provisioner.RemoveAsync(cancellationToken).GetAwaiter().GetResult(); break;
                case "add": profiles.AddAsync(BuildVersion(), cancellationToken).GetAwaiter().GetResult(); break;
                case "remove-profile": profiles.RemoveAsync(args[1], cancellationToken).GetAwaiter().GetResult(); break;
                case "signout-profile": profiles.SignOutAsync(args[1], cancellationToken).GetAwaiter().GetResult(); break;
                default: return 64;
            }
            log.Write("exit 0");
            return 0;
        }
        catch (Exception exception)
        {
            log.Write($"exit 1: {exception}");
            try { provisioner.RecordUnhandledFailureAsync(args[0], exception).GetAwaiter().GetResult(); }
            catch (Exception recordingError) { log.Write($"could not record failure in status.json: {recordingError.Message}"); }
            return 1;
        }
    }

    private static string BuildVersion() => typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
