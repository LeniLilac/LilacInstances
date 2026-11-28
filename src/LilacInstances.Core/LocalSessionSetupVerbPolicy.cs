namespace LilacInstances.Core;

/// <summary>Allowlist for the elevated setup helper's command line.</summary>
public static class LocalSessionSetupVerbPolicy
{
    public const int MaxInstances = 16;

    private static readonly HashSet<string> MachineVerbs = new(StringComparer.Ordinal)
    {
        "install",
        "repair",
        "remove",
        "add",
    };

    private static readonly HashSet<string> ProfileVerbs = new(StringComparer.Ordinal)
    {
        "remove-profile",
        "signout-profile",
    };

    public static bool IsRemoval(string verb) => string.Equals(verb, "remove", StringComparison.Ordinal);

    public static bool AreArgumentsAllowed(IReadOnlyList<string> arguments)
    {
        if (arguments.Count == 1) return MachineVerbs.Contains(arguments[0]);
        if (arguments.Count != 2) return false;
        return ProfileVerbs.Contains(arguments[0]) && IsProfileId(arguments[1]);
    }

    public static bool IsProfileId(string value) =>
        value.Length is > 0 and <= 32
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');
}
