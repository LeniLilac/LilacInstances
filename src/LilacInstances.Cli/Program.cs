using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using LilacInstances.Windows;

namespace LilacInstances.Cli;

/// <summary>
/// Scriptable front end for humans and coding agents. Every command supports --json.
/// Read-only commands (status, doctor, paths, logs, rdp) never prompt for UAC.
/// </summary>
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new(AtomicJsonFile.Options)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    private const string Usage = """
        lilac-instances <command> [args] [--json]

        Read-only (safe, no UAC):
          status                      Foundation state and every instance with its session state
          doctor                      Full health report: registry, TermService, payload, firewall,
                                      listener, accounts, credentials, latest setup log tail
          paths                       Every file location this tool owns
          logs [N]                    List setup logs (newest first), or print the Nth newest (1 = latest)
          rdp <instance-id>           Print the .rdp file that `open` would use (no password inside)

        Changes (show a UAC prompt, run the elevated LilacInstances.Setup.exe):
          setup                       First-time setup: creates instance-1 and the loopback RDP listener
          add                         Add another instance (up to 16)
          remove <instance-id>        Delete one instance account and its saved credentials
          signout <instance-id>       Sign the instance's Windows session out
          repair                      Re-verify and re-apply everything (run after Windows updates)
          remove-all                  Remove every instance and restore the original RDP config

        Per-user:
          open <instance-id>          Open the instance in mstsc
          size <instance-id> <W>x<H>  Set the viewport desktop size (e.g. 1920x1080)

        Agent control (lets AI agents see and use an instance; your own mouse and screen are untouched):
          mcp                         MCP server on stdin/stdout, for Claude, Codex and other MCP clients
          control <instance-id> on    Let agents control this instance (off by default)
          control <instance-id> off   Stop them, including anything they are doing right now

        Exit codes: 0 ok, 1 failed (doctor: at least one FAIL check), 2 usage error, 3 UAC declined.
        """;

    private static async Task<int> Main(string[] rawArgs)
    {
        bool json = rawArgs.Contains("--json", StringComparer.OrdinalIgnoreCase);
        string[] args = rawArgs.Where(arg => !string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        InstanceManagerClient client = InstanceManagerClient.CreateDefault();
        try
        {
            switch (args[0])
            {
                case "status":
                    return Print(json, await client.GetSnapshotAsync().ConfigureAwait(false), FormatSnapshot);
                case "doctor":
                    {
                        DoctorReport report = await new InstanceDoctor(client.Paths).RunAsync().ConfigureAwait(false);
                        Print(json, report, FormatDoctor);
                        return report.Checks.Any(check => check.Result == DoctorCheck.Fail) ? 1 : 0;
                    }
                case "paths":
                    return Print(json, InstanceDoctor.PathMap(client.Paths), map => string.Join(Environment.NewLine, map.Select(pair => $"{pair.Key,-32} {pair.Value}")));
                case "logs":
                    return Logs(client.Paths, args.ElementAtOrDefault(1), json);
                case "rdp":
                    {
                        InstanceProfileStatus entry = await FindAsync(client, Require(args, 1)).ConfigureAwait(false);
                        Console.Write(InstanceManagerClient.CreateRdpProfileContent(entry.Profile, entry.DisplaySize));
                        return 0;
                    }
                case "open":
                    await client.OpenAsync(Require(args, 1)).ConfigureAwait(false);
                    return Print(json, new { opened = args[1] }, _ => $"Opened {args[1]}.");
                case "size":
                    {
                        string id = Require(args, 1);
                        string[] parts = Require(args, 2).ToLowerInvariant().Split('x');
                        if (parts.Length != 2 || !int.TryParse(parts[0], out int width) || !int.TryParse(parts[1], out int height))
                            throw new UsageException("Size must look like 1920x1080.");
                        _ = await FindAsync(client, id).ConfigureAwait(false);
                        await InstanceManagerClient.SetDisplaySizeAsync(id, new InstanceDisplaySize(width, height)).ConfigureAwait(false);
                        return Print(json, new { id, width, height }, _ => $"{id} will open at {width} x {height}.");
                    }
                case "mcp":
                    await McpHost.RunAsync(client).ConfigureAwait(false);
                    return 0;
                case "control":
                    {
                        string id = Require(args, 1);
                        bool allow = Require(args, 2) switch { "on" => true, "off" => false, _ => throw new UsageException("Use 'control <instance-id> on' or 'off'.") };
                        _ = await FindAsync(client, id).ConfigureAwait(false);
                        await client.SetAgentControlAsync(id, allow).ConfigureAwait(false);
                        return Print(json, new { id, agent_control = allow }, _ => $"Agent control is {(allow ? "on" : "off")} for {id}.");
                    }
                case "setup": return Helper(json, await client.InstallAsync().ConfigureAwait(false));
                case "repair": return Helper(json, await client.RepairAsync().ConfigureAwait(false));
                case "remove-all": return Helper(json, await client.RemoveAllAsync().ConfigureAwait(false));
                case "add": return Helper(json, await client.AddAsync().ConfigureAwait(false));
                case "remove": return Helper(json, await client.RemoveAsync(Require(args, 1)).ConfigureAwait(false));
                case "signout": return Helper(json, await client.SignOutAsync(Require(args, 1)).ConfigureAwait(false));
                default:
                    throw new UsageException($"Unknown command '{args[0]}'.");
            }
        }
        catch (UsageException usage)
        {
            Console.Error.WriteLine(usage.Message);
            Console.Error.WriteLine("Run 'lilac-instances help' for commands.");
            return 2;
        }
        catch (Win32Exception declined) when (declined.NativeErrorCode == 1223)
        {
            Console.Error.WriteLine("The UAC prompt was declined; nothing changed.");
            return 3;
        }
        catch (Exception error)
        {
            if (json) Console.WriteLine(JsonSerializer.Serialize(new { error = error.Message, type = error.GetType().Name, detail = error.ToString() }, Json));
            else Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static int Print<T>(bool json, T value, Func<T, string> text)
    {
        Console.WriteLine(json ? JsonSerializer.Serialize(value, Json) : text(value));
        return 0;
    }

    private static int Helper(bool json, HelperResult result)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { exit_code = result.ExitCode, succeeded = result.Succeeded, log = result.LogPath, snapshot = result.Snapshot }, Json));
        }
        else
        {
            Console.WriteLine(result.Succeeded ? "Done." : $"Failed: {result.FailureDetail}");
            if (result.LogPath is not null) Console.WriteLine($"Log: {result.LogPath}");
            Console.WriteLine();
            Console.WriteLine(FormatSnapshot(result.Snapshot));
        }
        return result.Succeeded ? 0 : 1;
    }

    private static int Logs(LocalSessionPaths paths, string? index, bool json)
    {
        FileInfo[] logs = Directory.Exists(paths.LogsRoot)
            ? new DirectoryInfo(paths.LogsRoot).GetFiles("setup-*.log").OrderByDescending(file => file.Name).ToArray()
            : [];
        if (index is null)
            return Print(json, logs.Select(file => file.FullName).ToArray(), list => list.Length == 0 ? $"No setup logs in {paths.LogsRoot}." : string.Join(Environment.NewLine, list));
        if (!int.TryParse(index, out int n) || n < 1 || n > logs.Length) throw new UsageException($"Log index must be 1..{logs.Length}.");
        Console.Write(File.ReadAllText(logs[n - 1].FullName));
        return 0;
    }

    private static async Task<InstanceProfileStatus> FindAsync(InstanceManagerClient client, string id)
    {
        InstanceManagerSnapshot snapshot = await client.GetSnapshotAsync(probeHealth: false).ConfigureAwait(false);
        return snapshot.Profiles.SingleOrDefault(item => item.Profile.Id == id)
            ?? throw new UsageException($"No instance '{id}'. Known: {string.Join(", ", snapshot.Profiles.Select(item => item.Profile.Id).DefaultIfEmpty("(none)"))}.");
    }

    private static string Require(string[] args, int index) =>
        args.ElementAtOrDefault(index) ?? throw new UsageException($"'{args[0]}' needs more arguments.");

    private static string FormatSnapshot(InstanceManagerSnapshot snapshot)
    {
        List<string> lines =
        [
            $"State:  {snapshot.Status.State} ({snapshot.Status.StatusCode})",
            $"Detail: {snapshot.Status.Detail}",
        ];
        lines.AddRange(snapshot.Status.Problems.Select(problem => $"  ! {problem}"));
        lines.Add(string.Empty);
        if (snapshot.Profiles.Count == 0) lines.Add("No instances.");
        foreach (InstanceProfileStatus entry in snapshot.Profiles)
            lines.Add($"{entry.Profile.Id,-12} {entry.Profile.AccountName,-17} {entry.Profile.LoopbackAddress,-11} {entry.Session.State,-13} {entry.DisplaySize,-11} {(entry.AgentControl ? "agent control on" : "")}".TrimEnd());
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatDoctor(DoctorReport report)
    {
        List<string> lines =
        [
            $"LilacInstances {report.AppVersion} on {report.Machine} ({report.OsVersion}, elevated={report.Elevated})",
            string.Empty,
            $"Status: {report.Status.State} ({report.Status.StatusCode}): {report.Status.Detail}",
            .. report.Status.Problems.Select(problem => $"  problem: {problem}"),
            string.Empty,
        ];
        foreach (DoctorCheck check in report.Checks)
            lines.Add($"[{check.Result.ToUpperInvariant(),-4}] {check.Name,-28} {check.Detail}");
        if (report.LatestSetupLog is not null)
        {
            lines.Add(string.Empty);
            lines.Add($"Latest setup log: {report.LatestSetupLog}");
            lines.AddRange(report.LatestSetupLogTail.Select(line => "  " + line));
        }
        return string.Join(Environment.NewLine, lines);
    }

    private sealed class UsageException(string message) : Exception(message);
}
