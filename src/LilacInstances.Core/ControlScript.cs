using System.Globalization;

namespace LilacInstances.Core;

/// <summary>
/// The step language agents use, checked in full before anything is sent: a typo in the last step must not leave
/// the first ones half done. Output steps have every default filled in, so the helper only executes them.
/// </summary>
public static class ControlScript
{
    public const int MaxSteps = 100;

    /// <summary>Shown to agents as the tool description. Keep it in step with <see cref="ParseStep"/>.</summary>
    public const string Reference = """
        Points X Y are pixels of the full screenshot. [x] is optional; ms = milliseconds.
        Mouse
          click X Y [right|middle] [double] [safe]   safe = slower, for buttons that ignore fast clicks
          dclick X Y | rclick X Y | mclick X Y       double, right, middle click
          hover X Y [ms]                             move there and wait (300)
          move X Y                                   move only
          drag X1 Y1 X2 Y2 [ms] | rdrag ...          press, move in small steps, release (400)
          scroll X Y N | hscroll X Y N               N wheel notches there; + is up / right, - is down / left
          wheel DELTA                                one raw wheel event at the pointer (120 = one notch)
          look DX DY [ms]                            hold right mouse and move by DX DY: turns a game camera (250)
          moverel DX DY [ms]                         relative motion, for games that lock the pointer
          zoom N                                     N wheel notches at the screen centre; + is in
          park [br|bl|tr|tl]                         move the pointer to a corner to clear hover effects
        Keyboard (sent as scan codes, which games read)
          key COMBO [COMBO ...]                      press in order: key ctrl+a backspace; key f5
          down KEY [KEY ...] | up KEY [KEY ...]      hold or release; all held keys are released when the call ends
          hold KEYS ms [async]                       hold w or w,a for ms; async lets the next steps run meanwhile
          type TEXT                                  everything after "type " is typed exactly, without quotes
          paste TEXT                                 same, through the instance's clipboard: fast and exact
        Windows
          run PROGRAM [ARGS]                         start a program and bring its window to the front: run firefox; run "C:\My App\a.exe" -x
          windows                                    list open windows
          focus TITLE                                bring the window whose title contains TITLE to the front
        Waiting and looking
          wait ms
          settle [ms] [region X Y W H]               wait until the picture stops changing (at most 3000)
          waitchange [ms] [region X Y W H] [must]    wait until it differs from before the last input (2000); must = stop if it doesn't
          shot [LABEL] [grid] [region X Y W H]       screenshot now; grid draws coordinates, region enlarges that part
          burst N ms [LABEL]                         N frames, ms apart, on one contact sheet
        """;

    /// <param name="final">How to end: <c>settle</c>, <c>shot</c> or <c>none</c>.</param>
    public static IReadOnlyList<string[]> Parse(IReadOnlyList<string> steps, string final = "settle", bool grid = false)
    {
        if (steps.Count > MaxSteps) throw new FormatException($"Use at most {MaxSteps} steps per call.");
        if (final is not ("settle" or "shot" or "none")) throw new FormatException("final must be settle, shot or none.");
        List<string[]> parsed = [];
        for (int index = 0; index < steps.Count; index++)
        {
            try { parsed.AddRange(ParseStep(steps[index].TrimStart())); }
            catch (FormatException error) { throw new FormatException($"Step {index + 1} \"{steps[index]}\": {error.Message} Nothing was done."); }
        }
        if (final != "none") parsed.Add(["final", final, grid ? "grid" : ""]);
        return parsed;
    }

    private static IEnumerable<string[]> ParseStep(string step)
    {
        int space = step.IndexOfAny([' ', '\t', '\r', '\n']);
        string name = (space < 0 ? step : step[..space]).ToLowerInvariant();
        string rest = space < 0 ? string.Empty : step[(space + 1)..];
        if (name is "type" or "paste") return [[name, rest.Length > 0 ? rest : throw new FormatException("It needs text.")]];

        Arguments args = new(rest);
        IEnumerable<string[]> result = name switch
        {
            "click" => [Click(args, args.Choice("left", "right", "middle"), args.Flag("double") ? "2" : "1")],
            "dclick" => [Click(args, "left", "2")],
            "rclick" => [Click(args, "right", "1")],
            "mclick" => [Click(args, "middle", "1")],
            "hover" => [["move", args.Point(), args.Point()], ["wait", args.Duration(300)]],
            "move" => [["move", args.Point(), args.Point()]],
            "drag" or "rdrag" => [["drag", args.Point(), args.Point(), args.Point(), args.Point(), name == "drag" ? "left" : "right", args.Duration(400)]],
            "scroll" or "hscroll" => [["scroll", args.Point(), args.Point(), args.Number(-100, 100), name == "scroll" ? "vertical" : "horizontal"]],
            "wheel" => [["wheel", args.Number(-32_000, 32_000)]],
            "look" => [["look", args.Number(-20_000, 20_000), args.Number(-20_000, 20_000), args.Duration(250)]],
            "moverel" => [["moverel", args.Number(-20_000, 20_000), args.Number(-20_000, 20_000), args.Duration(0)]],
            "zoom" => [["zoom", args.Number(-100, 100)]],
            "park" => [["park", args.Choice("br", "bl", "tr", "tl")]],
            "key" => args.Rest().Select(combination => new[] { "key", Codes(ControlKeys.Parse(combination)) }).ToArray(),
            "down" or "up" => args.Rest().Select(key => new[] { name, Codes(ControlKeys.Parse(key)) }).ToArray(),
            "hold" or "walk" => [["hold", args.Flag("async") ? "async" : "", Codes(args.Text().Split(',').SelectMany(ControlKeys.Parse)), args.Duration(500)]],
            "run" => [["run", args.Text(), args.Remainder()]],
            "windows" => [["windows"]],
            "focus" => [["focus", args.Remainder() is { Length: > 0 } title ? title : throw new FormatException("It needs part of a window title.")]],
            "wait" => [["wait", args.Duration(null)]],
            "settle" => [["settle", .. args.Region(), args.Duration(3000)]],
            "waitchange" => [["waitchange", .. args.Region(), args.Flag("must") ? "must" : "", args.Duration(2000)]],
            "shot" => [["shot", .. args.Region(), args.Flag("grid") ? "grid" : "", args.Label("shot")]],
            "burst" => [["burst", args.Number(2, 12), args.Duration(150), args.Label("burst")]],
            _ => throw new FormatException("Unknown step."),
        };
        args.End();
        return result;
    }

    private static string[] Click(Arguments args, string button, string count) =>
        ["click", button, count, args.Flag("safe") ? "75" : "30", args.Point(), args.Point()];

    private static string Codes(IEnumerable<int> keys) => string.Join(',', keys);

    /// <summary>Flags and regions may stand anywhere, so they are taken out before the positional values are read.</summary>
    private sealed class Arguments
    {
        private readonly List<string> tokens = [];
        private readonly string text;
        private int firstTokenEnd;
        private int taken;

        public Arguments(string text)
        {
            this.text = text;
            int index = 0;
            while (true)
            {
                while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
                if (index >= text.Length) return;
                bool quoted = text[index] == '"';
                int start = quoted ? ++index : index;
                while (index < text.Length && (quoted ? text[index] != '"' : !char.IsWhiteSpace(text[index]))) index++;
                if (quoted && index >= text.Length) throw new FormatException("A quote is not closed.");
                tokens.Add(text[start..index]);
                if (quoted) index++;
                if (tokens.Count == 1) firstTokenEnd = index;
            }
        }

        public bool Flag(string name)
        {
            int index = tokens.FindIndex(token => token.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) tokens.RemoveAt(index);
            return index >= 0;
        }

        /// <summary>The first option is the default.</summary>
        public string Choice(params string[] options) => options.FirstOrDefault(Flag) ?? options[0];

        /// <summary>Four numbers, or four empty strings for the whole screen.</summary>
        public string[] Region()
        {
            int index = tokens.FindIndex(token => token.Equals("region", StringComparison.OrdinalIgnoreCase));
            if (index < 0) return ["", "", "", ""];
            if (tokens.Count < index + 5) throw new FormatException("region needs X Y W H.");
            string[] region = tokens.GetRange(index + 1, 4).Select((token, part) => Whole(token, part < 2 ? 0 : 4, 32_767)).ToArray();
            tokens.RemoveRange(index, 5);
            return region;
        }

        public string Text()
        {
            if (tokens.Count == 0) throw new FormatException("It needs more values.");
            string token = tokens[0];
            tokens.RemoveAt(0);
            taken++;
            return token;
        }

        public string Point() => Number(0, 32_767);

        public string Number(int minimum, int maximum) => Whole(Text(), minimum, maximum);

        public string Duration(int? fallback) =>
            tokens.Count == 0 && fallback is { } value ? value.ToString(CultureInfo.InvariantCulture) : Number(0, 50_000);

        public string Label(string fallback) => tokens.Count == 0 ? fallback : Text();

        public string[] Rest()
        {
            if (tokens.Count == 0) throw new FormatException("It needs at least one key.");
            string[] rest = [.. tokens];
            tokens.Clear();
            return rest;
        }

        /// <summary>The untouched text after whatever <see cref="Text"/> already took.</summary>
        public string Remainder()
        {
            string remainder = tokens.Count == 0 ? string.Empty : text[(taken > 0 ? firstTokenEnd : 0)..].Trim();
            tokens.Clear();
            return remainder;
        }

        public void End()
        {
            if (tokens.Count > 0) throw new FormatException($"Unexpected '{tokens[0]}'.");
        }

        private static string Whole(string token, int minimum, int maximum) =>
            int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number) && number >= minimum && number <= maximum
                ? number.ToString(CultureInfo.InvariantCulture)
                : throw new FormatException($"'{token}' must be a whole number from {minimum} to {maximum}.");
    }
}
