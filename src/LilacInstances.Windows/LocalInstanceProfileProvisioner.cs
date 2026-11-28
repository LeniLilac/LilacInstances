using LilacInstances.Core;
using Microsoft.Win32;

namespace LilacInstances.Windows;

/// <summary>Creates, repairs and removes a single instance account and its saved credentials.</summary>
internal sealed class LocalInstanceProfileProvisioner(LocalSessionPaths paths)
{
    private readonly InstanceAccountManager accounts = new();
    private readonly InstanceCredentialManager credentials = new();

    public static LocalInstanceProfile Create(int slot)
    {
        if (slot is < 1 or > LocalSessionSetupVerbPolicy.MaxInstances) throw new ArgumentOutOfRangeException(nameof(slot));
        return new LocalInstanceProfile
        {
            Id = $"instance-{slot}",
            DisplayName = $"Instance {slot}",
            AccountName = $"{LocalSessionValidation.AccountPrefix}{slot}",
            Slot = slot,
            LoopbackAddress = $"127.0.0.{slot + 1}",
        };
    }

    public Task<LocalInstanceProfile> ProvisionAsync(
        LocalInstanceProfile profile,
        bool repair,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string password = repair && accounts.Exists(profile.AccountName)
            ? ReadOrRotateCredential(profile)
            : InstanceCredentialManager.CreateRandomPassword();
        string instanceSid = accounts.EnsureCreated(profile.AccountName, password);
        accounts.SetPassword(profile.AccountName, password);
        LocalInstanceProfile provisioned = profile with { InstanceSid = instanceSid };

        // Two records: a generic "secret" the app reads to self-heal, and the TERMSRV/<ip> record mstsc uses.
        string qualified = QualifyLocalAccount(profile.AccountName);
        credentials.WriteSecret(paths.SecretCredentialTargetFor(profile), qualified, password);
        credentials.DeleteRdp(paths.CredentialTargetFor(profile));
        credentials.WriteRdp(paths.CredentialTargetFor(profile), qualified, password);

        new InstanceProfilePolicyApplier().Apply(profile.AccountName, password, instanceSid, new InstanceProfilePolicy());
        return Task.FromResult(provisioned);
    }

    public void Remove(LocalInstanceProfile profile)
    {
        InstanceSessionManager.LogoffAll(profile.AccountName);
        credentials.DeleteRdp(paths.CredentialTargetFor(profile));
        credentials.DeleteSecret(paths.SecretCredentialTargetFor(profile));
        string instanceSid = string.IsNullOrWhiteSpace(profile.InstanceSid)
            ? accounts.TryResolveSid(profile.AccountName) ?? string.Empty
            : profile.InstanceSid;
        accounts.Remove(profile.AccountName, GetWindowsProfilePath(instanceSid));
    }

    public static string QualifyLocalAccount(string accountName) => $"{Environment.MachineName}\\{accountName}";

    public static string? GetWindowsProfilePath(string sid)
    {
        if (string.IsNullOrWhiteSpace(sid)) return null;
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
        return key?.GetValue("ProfileImagePath") is string value ? Environment.ExpandEnvironmentVariables(value) : null;
    }

    private string ReadOrRotateCredential(LocalInstanceProfile profile)
    {
        try { return credentials.ReadPassword(paths.SecretCredentialTargetFor(profile)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            return InstanceCredentialManager.CreateRandomPassword();
        }
    }
}
