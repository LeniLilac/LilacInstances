using LilacInstances.Core;

namespace LilacInstances.Windows;

/// <summary>Lists anything that full removal should have deleted or restored but did not.</summary>
public sealed class LocalSessionCleanupVerifier(
    LocalSessionPaths paths,
    InstanceAccountManager accounts,
    InstanceCredentialManager credentials,
    FirewallIsolationManager firewall,
    RemoteDesktopCertificateManager rdpCertificates)
{
    public IReadOnlyList<string> Inspect(LocalSessionProvisioningManifest manifest)
    {
        List<string> unresolved = [];
        foreach (LocalInstanceProfile profile in manifest.InstanceProfiles)
        {
            if (accounts.Exists(profile.AccountName)) unresolved.Add($"Local account remains: {profile.AccountName}");
            if (credentials.ExistsRdp(paths.CredentialTargetFor(profile)))
                unresolved.Add($"Credential remains: {paths.CredentialTargetFor(profile)}");
            if (credentials.ExistsSecret(paths.SecretCredentialTargetFor(profile)))
                unresolved.Add($"Credential remains: {paths.SecretCredentialTargetFor(profile)}");
        }
        if (Directory.Exists(paths.ControlRoot)) unresolved.Add($"Control helper remains: {paths.ControlRoot}");
        if (firewall.RulesExist()) unresolved.Add("One or more LilacInstances firewall rules remain.");
        unresolved.AddRange(RegistryStateJournal.FindRestoreMismatches(manifest.OriginalSystemState));
        unresolved.AddRange(rdpCertificates.FindRestoreMismatches(manifest.OriginalSystemState));
        return unresolved;
    }
}

public sealed class LocalSessionCleanupException(IReadOnlyList<string> unresolved)
    : InvalidOperationException("Cleanup is incomplete: " + string.Join("; ", unresolved))
{
    public IReadOnlyList<string> UnresolvedResources { get; } = unresolved;
}
