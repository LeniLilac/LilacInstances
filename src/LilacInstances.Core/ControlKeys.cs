namespace LilacInstances.Core;

/// <summary>Turns key names such as <c>ctrl+shift+t</c> into Windows virtual-key codes, in press order.</summary>
public static class ControlKeys
{
    private static readonly Dictionary<string, int> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["esc"] = 0x1B, ["escape"] = 0x1B, ["tab"] = 0x09, ["space"] = 0x20,
        ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["lshift"] = 0xA0, ["rshift"] = 0xA1, ["lctrl"] = 0xA2, ["rctrl"] = 0xA3, ["lalt"] = 0xA4, ["ralt"] = 0xA5,
        ["capslock"] = 0x14, ["printscreen"] = 0x2C, ["pause"] = 0x13, ["menu"] = 0x5D,
        ["num0"] = 0x60, ["num1"] = 0x61, ["num2"] = 0x62, ["num3"] = 0x63, ["num4"] = 0x64,
        ["num5"] = 0x65, ["num6"] = 0x66, ["num7"] = 0x67, ["num8"] = 0x68, ["num9"] = 0x69,
        ["plus"] = 0xBB, ["="] = 0xBB, ["-"] = 0xBD, [","] = 0xBC, ["."] = 0xBE, ["/"] = 0xBF,
        [";"] = 0xBA, ["'"] = 0xDE, ["["] = 0xDB, ["]"] = 0xDD, ["\\"] = 0xDC, ["`"] = 0xC0,
    };

    public static IReadOnlyList<int> Parse(string combination)
    {
        return combination.Split('+', StringSplitOptions.TrimEntries).Select(ParseKey).ToArray();
    }

    private static int ParseKey(string name)
    {
        if (Names.TryGetValue(name, out int code)) return code;
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0])) return char.ToUpperInvariant(name[0]);
        if (name.Length is 2 or 3 && name[0] is 'f' or 'F' && int.TryParse(name[1..], out int number) && number is >= 1 and <= 24)
            return 0x6F + number;
        throw new FormatException($"Unknown key '{name}'. Use names like enter, esc, f5, ctrl+l or alt+tab.");
    }
}
