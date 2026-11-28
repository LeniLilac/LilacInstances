using System.ComponentModel;
using System.Runtime.InteropServices;
using LilacInstances.Core;
using Microsoft.Win32;

namespace LilacInstances.Windows;

/// <summary>
/// Loads the instance account's registry hive (creating its profile on first use) and writes the
/// <see cref="InstanceProfilePolicy"/> values into it. Runs inside the elevated setup helper.
/// </summary>
internal sealed class InstanceProfilePolicyApplier
{
    private const int Logon32LogonInteractive = 2;
    private const int Logon32ProviderDefault = 0;
    private const int ProfileNoUi = 1;

    public IReadOnlyList<string> Apply(
        string accountName,
        string password,
        string instanceSid,
        InstanceProfilePolicy policy)
    {
        LocalSessionValidationResult validation = LocalSessionValidation.Validate(policy);
        if (!validation.IsValid) throw new InvalidDataException(string.Join(" ", validation.Errors));
        IReadOnlyList<InstanceRegistryRule> rules = policy.RegistryRules;
        ArgumentException.ThrowIfNullOrWhiteSpace(accountName);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceSid);

        using RegistryKey? existing = Registry.Users.OpenSubKey(instanceSid, writable: true);
        if (existing is not null) return ApplyRules(existing, rules);

        if (!LogonUser(
                accountName,
                ".",
                password,
                Logon32LogonInteractive,
                Logon32ProviderDefault,
                out nint token))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Windows could not sign in {accountName} to load its profile.");
        }

        try
        {
            ProfileInfo profile = new()
            {
                Size = Marshal.SizeOf<ProfileInfo>(),
                Flags = ProfileNoUi,
                UserName = accountName,
            };
            bool loadedBySetup = LoadUserProfile(token, ref profile);
            int loadError = loadedBySetup ? 0 : Marshal.GetLastWin32Error();
            try
            {
                IReadOnlyList<string> applied;
                using (RegistryKey? root = Registry.Users.OpenSubKey(instanceSid, writable: true))
                {
                    if (root is null)
                        throw new Win32Exception(loadError, "Windows could not load the instance registry hive.");
                    applied = ApplyRules(root, rules);
                }
                if (loadedBySetup && !UnloadUserProfile(token, profile.Profile))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not unload the instance registry hive.");
                loadedBySetup = false;
                return applied;
            }
            catch
            {
                if (loadedBySetup) _ = UnloadUserProfile(token, profile.Profile);
                throw;
            }
        }
        finally
        {
            _ = CloseHandle(token);
        }
    }

    private static IReadOnlyList<string> ApplyRules(
        RegistryKey root,
        IEnumerable<InstanceRegistryRule> rules)
    {
        List<string> applied = [];
        foreach (InstanceRegistryRule rule in rules)
            ApplyRegistryRule(root, rule, applied);
        return applied;
    }

    internal static void ApplyRegistryRule(
        RegistryKey root,
        InstanceRegistryRule rule,
        ICollection<string> applied)
    {
        using RegistryKey key = root.CreateSubKey(rule.RelativeKey, writable: true)
            ?? throw new InvalidOperationException($"Instance registry policy could not create {rule.RelativeKey}.");
        if (rule.DeleteWhenPresent)
        {
            key.DeleteValue(rule.ValueName, throwOnMissingValue: false);
            if (key.GetValue(rule.ValueName, null) is not null)
                throw new InvalidOperationException($"Instance registry policy could not remove {rule.RelativeKey}|{rule.ValueName}.");
            applied.Add($"{rule.RelativeKey}|{rule.ValueName}|deleted");
            return;
        }

        RegistryValueKind kind = Enum.Parse<RegistryValueKind>(rule.ValueKind, ignoreCase: true);
        object value = kind == RegistryValueKind.DWord
            ? int.Parse(rule.EncodedValue, System.Globalization.CultureInfo.InvariantCulture)
            : rule.EncodedValue;
        key.SetValue(rule.ValueName, value, kind);
        object? observed = key.GetValue(rule.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (!Equals(observed, value) || key.GetValueKind(rule.ValueName) != kind)
            throw new InvalidOperationException($"Instance registry policy could not verify {rule.RelativeKey}|{rule.ValueName}.");
        applied.Add($"{rule.RelativeKey}|{rule.ValueName}");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProfileInfo
    {
        public int Size;
        public int Flags;
        public string? UserName;
        public string? ProfilePath;
        public string? DefaultPath;
        public string? ServerName;
        public string? PolicyPath;
        public nint Profile;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LogonUser(
        string userName,
        string domain,
        string password,
        int logonType,
        int logonProvider,
        out nint token);

    [DllImport("userenv.dll", EntryPoint = "LoadUserProfileW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LoadUserProfile(nint token, ref ProfileInfo profileInfo);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnloadUserProfile(nint token, nint profile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
