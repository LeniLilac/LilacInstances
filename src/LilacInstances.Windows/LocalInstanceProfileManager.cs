using LilacInstances.Core;

namespace LilacInstances.Windows;

/// <summary>Adds, removes and signs out individual instances once the machine foundation is set up.</summary>
public sealed class LocalInstanceProfileManager(LocalSessionPaths paths, SetupLog? log = null)
{
    private readonly ProvisioningJournalStore journalStore = new(paths);
    private readonly LocalSessionStatusStore statusStore = new(paths);
    private readonly InstanceAccountManager accounts = new();
    private readonly LocalInstanceProfileProvisioner profiles = new(paths);

    public async Task AddAsync(string appVersion, CancellationToken cancellationToken)
    {
        LocalSessionProvisioner.EnsureElevated();
        LocalSessionProvisioningManifest manifest = await ReadRequiredAsync(cancellationToken).ConfigureAwait(false);
        int slot = Enumerable.Range(1, LocalSessionSetupVerbPolicy.MaxInstances)
            .FirstOrDefault(candidate => manifest.InstanceProfiles.All(profile => profile.Slot != candidate));
        if (slot == 0) throw new InvalidOperationException($"At most {LocalSessionSetupVerbPolicy.MaxInstances} instances are supported.");
        LocalInstanceProfile pending = LocalInstanceProfileProvisioner.Create(slot);
        if (accounts.Exists(pending.AccountName))
            throw new InvalidOperationException($"The Windows account {pending.AccountName} already exists but is not in this tool's journal. Delete it first.");
        log?.Write($"add: slot {slot} -> {pending.AccountName} @ {pending.LoopbackAddress}");
        LocalInstanceProfile[] originalProfiles = [.. manifest.InstanceProfiles];
        manifest = manifest with
        {
            State = LocalSessionState.Installing,
            AppVersion = appVersion,
            InstanceProfiles = [.. originalProfiles, pending],
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };
        await journalStore.WriteAsync(manifest, cancellationToken).ConfigureAwait(false);
        try
        {
            LocalInstanceProfile provisioned = await profiles.ProvisionAsync(pending, repair: false, cancellationToken).ConfigureAwait(false);
            manifest = manifest with
            {
                State = LocalSessionState.Ready,
                InstanceProfiles = [.. originalProfiles, provisioned],
                CompletedSteps = AddStep(manifest.CompletedSteps, $"{provisioned.Id}-profile-verified"),
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            };
            await journalStore.WriteAsync(manifest, cancellationToken).ConfigureAwait(false);
            await LocalSessionProvisioner.WriteReadyAsync(statusStore, manifest, cancellationToken).ConfigureAwait(false);
            log?.Write($"add: {provisioned.Id} ready ({provisioned.InstanceSid})");
        }
        catch (Exception error)
        {
            log?.Write($"add failed, removing partial account: {error}");
            try { profiles.Remove(pending); }
            catch (Exception cleanupError) { log?.Write($"add cleanup failed: {cleanupError}"); }
            manifest = manifest with
            {
                State = LocalSessionState.Ready,
                InstanceProfiles = originalProfiles,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            };
            await journalStore.WriteAsync(manifest, cancellationToken).ConfigureAwait(false);
            await statusStore.WriteAsync(new LocalSessionStatus
            {
                State = LocalSessionState.Ready,
                StatusCode = "add-failed",
                Detail = $"Adding an instance failed; {originalProfiles.Length} instance(s) remain.",
                CompatibilityPassed = true,
                LoopbackIsolationPassed = true,
                PolicyVersion = manifest.PolicyVersion,
                AppVersion = manifest.AppVersion,
                Problems = [error.Message],
            }, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task RemoveAsync(string profileId, CancellationToken cancellationToken)
    {
        LocalSessionProvisioner.EnsureElevated();
        LocalSessionProvisioningManifest manifest = await ReadRequiredAsync(cancellationToken).ConfigureAwait(false);
        LocalInstanceProfile profile = Find(manifest, profileId);
        log?.Write($"remove-profile: {profile.Id} ({profile.AccountName})");
        profiles.Remove(profile);
        manifest = manifest with
        {
            State = LocalSessionState.Ready,
            InstanceProfiles = manifest.InstanceProfiles.Where(item => item.Id != profileId).ToArray(),
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };
        await journalStore.WriteAsync(manifest, cancellationToken).ConfigureAwait(false);
        await LocalSessionProvisioner.WriteReadyAsync(statusStore, manifest, cancellationToken).ConfigureAwait(false);
    }

    public async Task SignOutAsync(string profileId, CancellationToken cancellationToken)
    {
        LocalSessionProvisioner.EnsureElevated();
        LocalSessionProvisioningManifest manifest = await ReadRequiredAsync(cancellationToken).ConfigureAwait(false);
        LocalInstanceProfile profile = Find(manifest, profileId);
        log?.Write($"signout-profile: {profile.Id} ({profile.AccountName})");
        InstanceSessionManager.LogoffAll(profile.AccountName);
    }

    private static LocalInstanceProfile Find(LocalSessionProvisioningManifest manifest, string profileId) =>
        manifest.InstanceProfiles.SingleOrDefault(item => item.Id == profileId)
        ?? throw new InvalidOperationException($"No instance named {profileId} is configured.");

    private async Task<LocalSessionProvisioningManifest> ReadRequiredAsync(CancellationToken cancellationToken) =>
        await journalStore.ReadAsync(cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The instance manager is not set up yet.");

    private static IReadOnlyList<string> AddStep(IReadOnlyList<string> steps, string step) =>
        steps.Contains(step, StringComparer.Ordinal) ? steps : [.. steps, step];
}
