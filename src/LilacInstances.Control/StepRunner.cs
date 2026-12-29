using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LilacInstances.Core;

namespace LilacInstances.Control;

/// <summary>
/// Runs one list of steps from <c>ControlScript</c> and reports what happened. Whatever goes wrong, every held key
/// and button is released and the caller gets the screen as it was at that moment.
/// </summary>
internal sealed class StepRunner
{
    /// <summary>MCP clients give up on a tool call after about a minute (Codex: 60 s by default).</summary>
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(55);

    private readonly Func<bool> cancelled;
    private readonly Input input;
    private readonly Screen screen = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<string> log = [];
    private readonly List<ControlImage> images = [];
    private readonly List<Task> background = [];
    private volatile bool failed;

    /// <summary>How much the screen moves by itself (animations), so "settled" means back to that.</summary>
    private double ambient;
    private byte[]? beforeFirstInput;
    private Bitmap? beforeLastInput;
    private long lastInput = -1;

    public StepRunner(Func<bool> cancelled)
    {
        this.cancelled = cancelled;
        input = new Input(Pause);
    }

    public ControlResponse Run(IReadOnlyList<string[]> steps)
    {
        _ = Native.TimeBeginPeriod(1);
        try
        {
            if (steps.Any(step => step[0] is "settle" or "waitchange" || (step[0] == "final" && step[1] == "settle"))) MeasureAmbient();
            foreach (string[] step in steps)
            {
                if (step[0] == "final") FinishBackground();
                Check();
                Execute(step);
            }
            FinishBackground();
            return Respond(succeeded: true);
        }
        catch (Exception error)
        {
            failed = true;
            log.Add($"STOPPED: {error.Message}");
            try { Capture("at stop", null, grid: false); }
            catch (Exception) { } // The first error already says what is wrong.
            return Respond(succeeded: false);
        }
        finally
        {
            failed = true; // Ends holds that are still running.
            try { Task.WaitAll([.. background]); }
            catch (AggregateException) { }
            input.ReleaseAll();
            beforeLastInput?.Dispose();
            _ = Native.TimeEndPeriod(1);
        }
    }

    private ControlResponse Respond(bool succeeded) => new(succeeded, string.Join("\n", log), images);

    private void Execute(string[] step)
    {
        int Number(int index) => int.Parse(step[index], CultureInfo.InvariantCulture);
        Point At(int index) => screen.ToReal(Number(index), Number(index + 1));
        int[] Keys(int index) => Array.ConvertAll(step[index].Split(','), code => int.Parse(code, CultureInfo.InvariantCulture));
        Rectangle? Region() => step[1].Length == 0 ? null : new Rectangle(Number(1), Number(2), Number(3), Number(4));

        switch (step[0])
        {
            case "click":
                Point target = At(4);
                Act($"{(step[2] == "2" ? "double " : "")}{step[1]} click {step[4]},{step[5]}", () => input.Click(target, step[1], Number(2), Number(3)));
                break;
            case "move":
                Point destination = At(1);
                Act($"move {step[1]},{step[2]}", () => input.Place(destination));
                break;
            case "drag":
                Point from = At(1), to = At(3);
                Act($"{step[5]} drag {step[1]},{step[2]} to {step[3]},{step[4]}", () => input.Drag(from, to, step[5], Number(6)));
                break;
            case "scroll":
                Point list = At(1);
                Act($"scroll {step[3]} at {step[1]},{step[2]}", () => input.Scroll(list, Number(3), step[4] == "horizontal"));
                break;
            case "wheel": Act($"wheel {step[1]}", () => input.Wheel(Number(1))); break;
            case "zoom": Act($"zoom {step[1]}", () => input.Scroll(Center(), Number(1), horizontal: false)); break;
            case "look": Act($"look {step[1]},{step[2]}", () => input.Look(Center(), Number(1), Number(2), Number(3))); break;
            case "moverel": Act($"moverel {step[1]},{step[2]}", () => input.MoveRelative(Number(1), Number(2), Number(3))); break;
            case "park":
                Size size = screen.ViewSize;
                Point corner = screen.ToReal(step[1][1] == 'r' ? size.Width - 30 : 30, step[1][0] == 'b' ? size.Height - 60 : 30);
                Act($"park {step[1]}", () => input.Place(corner));
                break;
            case "key": Act("key", () => input.Press(Keys(1))); break;
            case "down": Act("keys down", () => Array.ForEach(Keys(1), input.KeyDown)); break;
            case "up": Act("keys up", () => Array.ForEach(Keys(1), input.KeyUp)); break;
            case "hold":
                int[] held = Keys(2);
                int milliseconds = Number(3);
                Act($"hold {milliseconds} ms{(step[1] == "async" ? " (async)" : "")}", () =>
                {
                    if (step[1] == "async") background.Add(Task.Run(() => input.Press(held, milliseconds)));
                    else input.Press(held, milliseconds);
                });
                break;
            case "type": Act($"type {step[1].Length} characters", () => input.Type(step[1])); break;
            case "paste": Act($"paste {step[1].Length} characters", () => Clipboard.Paste(step[1], () => input.Press([0x11, 0x56]))); break;
            case "run":
                string? opened = null;
                Act($"run {step[1]}", () => opened = Windows.Run(step[1], step[2], Pause));
                Note(opened is null ? "no new window appeared yet" : $"in front: {opened}");
                break;
            case "focus":
                string title = string.Empty;
                Act("focus", () => title = Windows.Focus(step[1], Pause));
                Note($"in front: {title}");
                break;
            case "windows": Note("windows, front to back:\n" + string.Join("\n", Windows.List().Select(window => "  " + window.Title))); break;
            case "wait": Pause(Number(1)); break;
            case "settle": Note(Settle(Number(5), Region()) is { } seconds ? $"settled after {seconds:0.0}s" : "still moving"); break;
            case "waitchange":
                bool changed = WaitForChange(Number(6), Region());
                Note(changed ? "the screen changed" : "NO CHANGE on screen");
                if (!changed && step[5] == "must") throw new InvalidOperationException("The screen was expected to change and didn't.");
                break;
            case "shot": Capture(step[6], Region(), step[5] == "grid"); break;
            case "burst": Burst(Number(1), Number(2), step[3]); break;
            case "final": Finish(step[1] == "settle", step[2] == "grid"); break;
            default: throw new InvalidOperationException($"The control helper doesn't know '{step[0]}'.");
        }
    }

    /// <summary>Remembers the screen from just before an input, so later steps can tell whether it did anything.</summary>
    private void Act(string description, Action action)
    {
        beforeLastInput?.Dispose();
        beforeLastInput = screen.Grab();
        beforeFirstInput ??= screen.Sample(beforeLastInput, null);
        action();
        lastInput = clock.ElapsedMilliseconds;
        Note(description);
    }

    private void Finish(bool settle, bool grid)
    {
        double? seconds = settle ? Settle(3000, null) : null;
        byte[] now = Capture("final", null, grid);
        string text = !settle ? "final screenshot taken" : seconds is { } value ? $"final screenshot, settled after {value:0.0}s" : "final screenshot, still moving";
        if (beforeFirstInput is not null)
        {
            double change = Screen.Difference(beforeFirstInput, now);
            text += $", {change:P1} of the screen changed since the first input";
            if (change < 0.002) text += " (NOTHING VISIBLE HAPPENED: check that the input landed)";
        }
        Note(text);
    }

    private byte[] Capture(string label, Rectangle? region, bool grid)
    {
        using Bitmap frame = screen.Grab();
        images.Add(screen.View(frame, label, region, grid));
        return screen.Sample(frame, null);
    }

    private void Burst(int count, int interval, string label)
    {
        List<(Bitmap Frame, string Label)> frames = [];
        try
        {
            long start = clock.ElapsedMilliseconds;
            for (int index = 0; index < count; index++)
            {
                Pause((int)Math.Max(0, start + (index * (long)interval) - clock.ElapsedMilliseconds));
                frames.Add((screen.Grab(), $"+{clock.ElapsedMilliseconds - start} ms"));
            }
            images.Add(screen.Sheet(frames, label));
            Note($"burst of {count} frames");
        }
        finally { frames.ForEach(frame => frame.Frame.Dispose()); }
    }

    private void MeasureAmbient()
    {
        byte[]? previous = null;
        for (int index = 0; index < 4; index++)
        {
            byte[] sample = Sample(null);
            if (previous is not null) ambient = Math.Max(ambient, Screen.Difference(previous, sample));
            previous = sample;
            Pause(70);
        }
    }

    /// <summary>
    /// Settled means two near-still comparisons in a row, or a steady low level of motion (water, idle characters)
    /// rather than a transition that is still dying down. Returns the seconds it took, or null when time ran out.
    /// </summary>
    private double? Settle(int limit, Rectangle? region)
    {
        long start = clock.ElapsedMilliseconds;
        if (lastInput >= 0) Pause((int)Math.Max(0, lastInput + 150 - start)); // Give the input time to show.
        double still = Math.Max(0.004, (ambient * 1.5) + 0.003);
        List<double> changes = [];
        byte[] previous = Sample(region);
        while (clock.ElapsedMilliseconds - start <= limit)
        {
            Pause(60);
            byte[] sample = Sample(region);
            changes.Add(Screen.Difference(previous, sample));
            previous = sample;
            double[] recent = changes.Skip(Math.Max(0, changes.Count - 4)).ToArray();
            bool quiet = recent.Length >= 2 && recent.Skip(recent.Length - 2).Max() <= still;
            bool steady = recent.Length == 4 && recent.Max() <= 0.08 && recent.Max() - recent.Min() <= Math.Max(0.006, 0.35 * recent.Average());
            if (quiet || steady) return (clock.ElapsedMilliseconds - start) / 1000.0;
        }
        return null;
    }

    private bool WaitForChange(int limit, Rectangle? region)
    {
        byte[] reference = beforeLastInput is null ? Sample(region) : screen.Sample(beforeLastInput, region);
        double threshold = Math.Max(0.01, (ambient * 2) + 0.005);
        long start = clock.ElapsedMilliseconds;
        while (clock.ElapsedMilliseconds - start <= limit)
        {
            if (Screen.Difference(reference, Sample(region)) > threshold) return true;
            Pause(40);
        }
        return false;
    }

    private byte[] Sample(Rectangle? region)
    {
        using Bitmap frame = screen.Grab();
        return screen.Sample(frame, region);
    }

    private Point Center() => screen.ToReal(screen.ViewSize.Width / 2, screen.ViewSize.Height / 2);

    private void Note(string text) => log.Add($"[{clock.ElapsedMilliseconds / 1000.0:0.00}s] {text}");

    private void FinishBackground()
    {
        foreach (Task task in background) task.GetAwaiter().GetResult();
        background.Clear();
    }

    /// <summary>Every wait goes through here, so a run ends promptly when it should.</summary>
    private void Pause(int milliseconds)
    {
        long end = clock.ElapsedMilliseconds + milliseconds;
        while (true)
        {
            Check();
            long left = end - clock.ElapsedMilliseconds;
            if (left <= 0) return;
            Thread.Sleep((int)Math.Min(left, 25));
        }
    }

    private void Check()
    {
        if (failed) throw new OperationCanceledException("Another step failed.");
        if (cancelled()) throw new OperationCanceledException("The call was cancelled, or agent control was turned off.");
        if (clock.Elapsed > TimeLimit) throw new TimeoutException($"One call can run for {TimeLimit.TotalSeconds:0} seconds. Split it into smaller ones.");
    }
}
