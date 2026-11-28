namespace LilacInstances.Windows;

/// <summary>
/// Plain-text, append-only log for one setup-helper run, written to %ProgramData%\LilacInstances\Logs.
/// Contains full exception text so an agent (or a friend) can diagnose failures from the file alone.
/// Never contains passwords.
/// </summary>
public sealed class SetupLog
{
    private readonly object gate = new();

    public SetupLog(LocalSessionPaths paths, string verb)
    {
        Directory.CreateDirectory(paths.LogsRoot);
        FilePath = Path.Combine(paths.LogsRoot, $"setup-{DateTime.Now:yyyyMMdd-HHmmss}-{verb}.log");
        Write($"LilacInstances setup helper {typeof(SetupLog).Assembly.GetName().Version} verb={verb} os={Environment.OSVersion.VersionString} user={Environment.UserName}");
        Prune(paths.LogsRoot, keep: 50);
    }

    public string FilePath { get; }

    public void Write(string message)
    {
        lock (gate)
        {
            try { File.AppendAllText(FilePath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void Prune(string root, int keep)
    {
        try
        {
            foreach (FileInfo old in new DirectoryInfo(root).GetFiles("setup-*.log").OrderByDescending(file => file.Name).Skip(keep))
                old.Delete();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
