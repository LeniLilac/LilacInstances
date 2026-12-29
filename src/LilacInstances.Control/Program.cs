using System;

namespace LilacInstances.Control;

/// <summary>
/// Lets the owner's agents see and control one instance's desktop. Two modes, both as the instance account:
/// <c>start</c> runs briefly in the owner's session and launches <c>serve</c> in the instance's session.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 3) return 64;
        try
        {
            // Screenshots and clicks must share real pixels at any scaling.
            Native.SetProcessDpiAwarenessContext(Native.PerMonitorAwareV2);
            switch (args[0])
            {
                case "start": SessionLauncher.Start(args[1], args[2]); return 0;
                case "serve": ControlServer.Run(args[1], args[2]); return 0;
                default: return 64;
            }
        }
        catch (Exception error) { return error.HResult; }
    }
}
