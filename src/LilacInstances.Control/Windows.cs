using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace LilacInstances.Control;

/// <summary>Finds and activates windows inside this session.</summary>
internal static class Windows
{
    private const int Cloaked = 14, Restore = 9, ExtendedStyle = -20;
    private const int ToolWindow = 0x80, NoActivate = 0x08000000;
    private const byte Alt = 0x12;

    public static IReadOnlyList<(IntPtr Handle, string Title)> List()
    {
        List<(IntPtr, string)> windows = [];
        Native.EnumWindows((window, _) =>
        {
            StringBuilder title = new(256);
            bool shown = Native.IsWindowVisible(window)
                && (Native.GetWindowLong(window, ExtendedStyle) & (ToolWindow | NoActivate)) == 0
                && Native.GetWindowText(window, title, title.Capacity) > 0
                && (Native.DwmGetWindowAttribute(window, Cloaked, out int cloaked, sizeof(int)) != 0 || cloaked == 0);
            if (shown) windows.Add((window, title.ToString()));
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    public static string Focus(string text, Action<int> pause)
    {
        (IntPtr window, string title) = List().FirstOrDefault(item => item.Title.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
        if (window == IntPtr.Zero) throw new InvalidOperationException($"No open window has '{text}' in its title.");
        Activate(window, title, pause);
        return title;
    }

    /// <summary>
    /// Starts a program and brings its window forward; Windows would leave it behind the current one. Returns null
    /// if no new window shows up in time, e.g. because the program reused one or is still loading.
    /// </summary>
    public static string? Run(string program, string arguments, Action<int> pause)
    {
        HashSet<IntPtr> before = [.. List().Select(item => item.Handle)];
        using (Process.Start(new ProcessStartInfo(program, arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        })) { }
        for (int attempt = 0; attempt < 60; attempt++)
        {
            pause(100);
            (IntPtr window, string title) = List().FirstOrDefault(item => !before.Contains(item.Handle));
            if (window == IntPtr.Zero) continue;
            Activate(window, title, pause);
            return title;
        }
        return null;
    }

    private static void Activate(IntPtr window, string title, Action<int> pause)
    {
        if (Native.IsIconic(window)) Native.ShowWindow(window, Restore);
        for (int attempt = 0; attempt < 5 && Native.GetForegroundWindow() != window; attempt++)
        {
            // Windows only lets a background process change the front window right after an Alt press.
            Native.KeyboardEvent(Alt, 0, 0, IntPtr.Zero);
            Native.SetForegroundWindow(window);
            Native.KeyboardEvent(Alt, 0, Native.KeyUp, IntPtr.Zero);
            pause(100);
        }
        if (Native.GetForegroundWindow() != window) throw new InvalidOperationException($"Windows refused to bring '{title}' to the front. Click it instead.");
        pause(120); // Games need a moment to take keyboard focus.
    }
}
