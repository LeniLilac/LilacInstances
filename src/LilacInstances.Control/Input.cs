using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace LilacInstances.Control;

/// <summary>
/// Mouse and keyboard input that games accept, in real screen pixels. Roblox only notices a pointer that actually
/// moved, ignores absolute motion while a button is held, and reads scan codes, so placements add a 1 px wiggle,
/// drags use relative motion, and keys are sent as scan codes.
/// </summary>
internal sealed class Input(Action<int> pause)
{
    private const int Shift = 0x10, CapsLock = 0x14, PrintScreen = 0x2C;
    private const uint DeadKey = 0x80000000;

    /// <summary>Some apps look up Shift, Ctrl and Alt a little after the key itself, so they must not change right away.</summary>
    private const int ModifierGap = 25;

    private readonly HashSet<int> heldKeys = [];
    private readonly HashSet<string> heldButtons = [];

    public void Place(Point target)
    {
        int wiggle = target.X > 1 ? -1 : 1;
        for (int round = 0; round < 2; round++)
        {
            SetPosition(target);
            Send(Mouse(Native.MouseMove, wiggle), Mouse(Native.MouseMove, -wiggle));
            SetPosition(target);
        }
    }

    public void Click(Point target, string button, int count, int settleMilliseconds)
    {
        Place(target);
        pause(settleMilliseconds);
        Place(target);
        for (int index = 0; index < count; index++)
        {
            if (index > 0) pause(60);
            Hold(button, () => pause(30));
        }
    }

    public void Drag(Point from, Point to, string button, int milliseconds)
    {
        Place(from);
        pause(30);
        Hold(button, () =>
        {
            pause(100);
            MoveRelative(to.X - from.X, to.Y - from.Y, milliseconds);
            SetPosition(to); // Pointer acceleration bends relative motion; land exactly.
            Send(Mouse(Native.MouseMove, 1), Mouse(Native.MouseMove, -1));
            pause(100);
        });
    }

    public void Look(Point center, int x, int y, int milliseconds)
    {
        Place(center);
        pause(30);
        Hold("right", () =>
        {
            pause(50);
            MoveRelative(x, y, milliseconds);
            pause(50);
        });
    }

    public void MoveRelative(int x, int y, int milliseconds)
    {
        int steps = Math.Max(1, milliseconds / 8), doneX = 0, doneY = 0;
        Stopwatch clock = Stopwatch.StartNew();
        for (int step = 1; step <= steps; step++)
        {
            int nextX = (int)((long)x * step / steps), nextY = (int)((long)y * step / steps);
            Send(Mouse(Native.MouseMove, nextX - doneX, nextY - doneY));
            (doneX, doneY) = (nextX, nextY);
            int wait = (int)(((long)milliseconds * step / steps) - clock.ElapsedMilliseconds);
            if (wait > 0) pause(wait);
        }
    }

    /// <summary>One notch at a time, so lists that scroll per event follow along.</summary>
    public void Scroll(Point target, int notches, bool horizontal)
    {
        Place(target);
        for (int notch = 0; notch < Math.Abs(notches); notch++)
        {
            pause(30);
            Wheel(120 * Math.Sign(notches), horizontal);
        }
    }

    public void Wheel(int delta, bool horizontal = false) => Send(Mouse(horizontal ? Native.HorizontalWheel : Native.Wheel, data: delta));

    public void Press(int[] keys, int holdMilliseconds = 40)
    {
        try
        {
            foreach (int key in keys)
            {
                KeyDown(key);
                pause(12);
            }
            pause(holdMilliseconds);
            if (keys.Length > 1)
            {
                KeyUp(keys[keys.Length - 1]);
                pause(ModifierGap);
            }
        }
        finally
        {
            for (int index = keys.Length - 1; index >= 0; index--) KeyUp(keys[index]);
        }
        pause(keys.Length > 1 ? 2 * ModifierGap : 20);
    }

    public void KeyDown(int key)
    {
        Send(Key(key, up: false));
        lock (heldKeys) heldKeys.Add(key);
    }

    public void KeyUp(int key)
    {
        lock (heldKeys)
        {
            if (!heldKeys.Remove(key)) return;
        }
        Send(Key(key, up: true));
    }

    public void ReleaseAll()
    {
        int[] keys;
        lock (heldKeys) keys = [.. heldKeys];
        foreach (int key in keys) KeyUp(key);
        foreach (string button in heldButtons) Send(Mouse(ButtonFlags(button).Up));
        heldButtons.Clear();
    }

    /// <summary>
    /// Uses real key presses where the keyboard layout has the character. Unicode input is only the fallback:
    /// some apps (Windows 11 Notepad) read it late and mix characters up unless it is sent slowly.
    /// </summary>
    public void Type(string text)
    {
        IntPtr layout = Native.GetKeyboardLayout(Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), IntPtr.Zero));
        bool capsLock = (Native.GetKeyState(CapsLock) & 1) != 0;
        foreach (char character in text.Replace("\r\n", "\n"))
        {
            if (character is '\n' or '\t')
            {
                SetShift(false);
                Press([character == '\n' ? 0x0D : 0x09], 20);
                continue;
            }
            int scan = Native.VkKeyScanEx(character, layout);
            int key = scan & 0xFF;
            bool typable = scan >> 8 is 0 or 1
                && (Native.MapVirtualKeyEx((uint)key, 2, layout) & DeadKey) == 0
                && !(capsLock && char.IsLetter(character));
            SetShift(typable && scan >> 8 == 1);
            if (!typable)
            {
                Send(Unicode(character, up: false), Unicode(character, up: true));
                pause(40);
                continue;
            }
            Send(Key(key, up: false), Key(key, up: true));
            pause(10);
        }
        SetShift(false);
    }

    private void SetShift(bool down)
    {
        lock (heldKeys)
        {
            if (heldKeys.Contains(Shift) == down) return;
        }
        pause(ModifierGap);
        if (down) KeyDown(Shift);
        else KeyUp(Shift);
        pause(ModifierGap);
    }

    private void Hold(string button, Action action)
    {
        (uint down, uint up) = ButtonFlags(button);
        Send(Mouse(down));
        heldButtons.Add(button);
        try { action(); }
        finally
        {
            Send(Mouse(up));
            heldButtons.Remove(button);
        }
    }

    private static (uint Down, uint Up) ButtonFlags(string button) => button switch
    {
        "right" => (Native.RightDown, Native.RightUp),
        "middle" => (Native.MiddleDown, Native.MiddleUp),
        _ => (Native.LeftDown, Native.LeftUp),
    };

    private static void SetPosition(Point target)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (Native.SetCursorPos(target.X, target.Y) && Native.GetCursorPos(out Point actual) && actual == target) return;
            Thread.Sleep(20);
        }
        throw new InvalidOperationException("The pointer won't stay where it is put. A game has probably locked it: use look or moverel, or turn its mouse lock off.");
    }

    private static Native.Input Mouse(uint flags, int x = 0, int y = 0, int data = 0) => new()
    {
        Type = Native.InputMouse,
        Data = new Native.InputData { Mouse = new Native.MouseInput { X = x, Y = y, Data = data, Flags = flags } },
    };

    private static Native.Input Unicode(char character, bool up) => new()
    {
        Type = Native.InputKeyboard,
        Data = new Native.InputData { Keyboard = new Native.KeyboardInput { Scan = character, Flags = Native.KeyUnicode | (up ? Native.KeyUp : 0) } },
    };

    private static Native.Input Key(int key, bool up)
    {
        // Page Up/Down, End, Home, arrows, Insert, Delete, right Ctrl/Alt, Win and Menu sit on the extended part of the keyboard.
        bool extended = key is (>= 0x21 and <= 0x28) or 0x2D or 0x2E or 0x5B or 0x5D or 0xA3 or 0xA5;
        uint scan = key == PrintScreen ? 0 : Native.MapVirtualKey((uint)key, 0);
        return new Native.Input
        {
            Type = Native.InputKeyboard,
            Data = new Native.InputData
            {
                Keyboard = new Native.KeyboardInput
                {
                    Key = (ushort)key,
                    Scan = (ushort)scan,
                    Flags = (scan != 0 ? Native.KeyScanCode : 0) | (extended ? Native.KeyExtended : 0) | (up ? Native.KeyUp : 0),
                },
            },
        };
    }

    private static void Send(params Native.Input[] inputs)
    {
        if (Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Native.Input))) != inputs.Length)
            throw new InvalidOperationException("Windows refused the input. Check that the instance's window is open and that no admin window is in front inside it.");
    }
}
