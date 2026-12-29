using System.Security.Principal;
using LilacInstances.Core;

namespace LilacInstances.Windows;

/// <summary>
/// Machine-level setup, repair and full removal. Runs only inside the elevated setup helper.
/// Every Windows change is journaled first so failures roll back and removal restores the original state.
/// </summary>
public sealed class LocalSessionProvisioner(LocalSessionPaths paths, SetupLog? log = null)
{
    private readonly ProvisioningJournalStore journalStore = new(paths);
    private readonly LocalSessionStatusStore statusStore = new(paths);
    private readonly InstanceCredentialManager credentials = new();
    private readonly InstanceAccountManager accounts = new();
    private readonly LocalInstanceProfileProvisioner profileProvisioner = new(paths);
    private readonly FirewallIsolationManager firewall = new();
    private readonly TermServiceConfigurationManager termService = new(paths);
    private readonly RemoteDesktopCertificateManager rdpCertificates = new();
    private readonly LocalSessionCleanupVerifier cleanupVerifier = new(
        paths,
        new InstanceAccountManager(),
        new InstanceCredentialManager(),
        new FirewallIsolationManager(),
        new RemoteDesktopCertificateManager());

    public async Task InstallOrRepairAsync(string appVersion, bool repair, CancellationToken cancellationToken)
    {
        EnsureElevated();
        LocalSessionProvisioningManifest? existing = await journalStore.ReadAsync(cancellationToken).ConfigureAwait(false);
        Log($"{(repair ? "repair" : "install")}: journal {(existing is null ? "absent" : $"present ({existing.InstanceProfiles.Count} instance(s), state {existing.State})")}");
        if (!repair && existing is not null) throw new InvalidOperationException("Already set up. Use Repair or Remove all.");
        if (repair && existing is null) throw new InvalidOperationException("Nothing to repair. Use Set up instead.");
        LocalInstanceProfile first = LocalInstanceProfileProvisioner.Create(1);
        if (!repair && accounts.Exists(first.AccountName))
            throw new InvalidOperationException($"The Windows account {first.AccountName} already exists but is not in this tool's journal. Delete it or pick Repair.");
        if (repair && existing is not null &&
            await FinalizeCompletedRollbackAsync(existing, cancellationToken).ConfigureAwait(false))
        {
            Log("repair: previous rollback had already completed; journal cleared.");
            return;
        }

        await statusStore.WriteAsync(new LocalSessionStatus { State = LocalSessionState.Installing, StatusCode = repair ? "repairing" : "installing", Detail = "Setting up Windows instances." }, cancellationToken).ConfigureAwait(false);
        NativePayloadVerification payload;
        LocalSessionCompatibilityResult compatibility;
        try
        {
            if (!repair && credentials.ExistsRdp(paths.CredentialTargetFor(first)))
                throw new InvalidOperationException($"A saved RDP credential already exists for {first.LoopbackAddress}; it will not be overwritten. Remove it in Credential Manager first.");
            payload = await new NativePayloadVerifier(paths.SourcePayloadRoot).VerifyAsync(cancellationToken).ConfigureAwait(false);
            if (!payload.IsValid) throw new InvalidDataException(string.Join(" ", payload.Errors));
            Log($"payload: bundled TermWrap {payload.Version} verified at {paths.SourcePayloadRoot}");
            compatibility = await new LocalSessionCompatibilityProbe(paths)
                .ProbeAsync(repair ? LocalSessionProbePurpose.Repair : LocalSessionProbePurpose.Install, cancellationToken)
                .ConfigureAwait(false);
            Log($"compatibility: compatible={compatibility.IsCompatible} cached={compatibility.UsedCachedEvidence} os={compatibility.OsBuild} problems=[{string.Join(" | ", compatibility.Problems)}]");
            if (!compatibility.IsCompatible) throw new PlatformNotSupportedException(string.Join(" ", compatibility.Problems));
        }
        catch (Exception preflightError)
        {
            Log($"preflight rejected: {preflightError}");
            await statusStore.WriteAsync(new LocalSessionStatus
            {
                State = existing is null ? LocalSessionState.Absent : LocalSessionState.Degraded,
                StatusCode = "preflight-rejected",
                Detail = "Windows was not changed because the preflight checks did not pass.",
                Problems = [preflightError.Message],
            }, cancellationToken).ConfigureAwait(false);
            throw;
        }

        IReadOnlyList<RegistryMutation> mutations = termService.GetMutations();
        LocalSessionProvisioningManifest manifest;
        try
        {
            manifest = existing is null ? new LocalSessionProvisioningManifest
            {
                State = LocalSessionState.Installing,
                OsBuild = compatibility.OsBuild,
                AppVersion = appVersion,
                PolicyVersion = InstanceProfilePolicy.CurrentVersion,
                InstanceProfiles = [first],
                NativePayloadVersion = payload.Version,
                NativePayload = payload.Files,
                CompatibilityEvidence = compatibility.Evidence,
                OriginalSystemState =
                [
                    .. RegistryStateJournal.Capture(mutations),
                    .. rdpCertificates.CaptureBaseline(),
                ],
                OwnedResources =
                [
                    new("firewall-rule", FirewallIsolationManager.TcpRule),
                    new("firewall-rule", FirewallIsolationManager.UdpRule),
                    new("directory", paths.InstalledPayloadRoot),
                ],
            } : existing with
            {
                State = LocalSessionState.Installing,
                OsBuild = compatibility.OsBuild,
                AppVersion = appVersion,
                PolicyVersion = InstanceProfilePolicy.CurrentVersion,
                NativePayloadVersion = payload.Version,
                NativePayload = payload.Files,
                CompatibilityEvidence = compatibility.Evidence,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            };
            manifest = manifest with { CompletedSteps = AddStep(manifest, "native-preflight-passed") };
            await journalStore.WriteAsync(manifest, cancellationToken).ConfigureAwait(false);
            Log($"journal written: {paths.JournalPath}");
        }
        catch (Exception preparationError)
        {
            Log($"preparation failed: {preparationError}");
            await statusStore.WriteAsync(new LocalSessionStatus
            {
                State = existing is null ? LocalSessionState.Absent : LocalSessionState.Degraded,
                StatusCode = "setup-preparation-failed",
                Detail = "Setup stopped before Windows was changed.",
                Problems = [preparationError.Message],
            }, cancellationToken).ConfigureAwait(false);
            throw;
        }

        try
        {
            NativePayloadVerification staged = await NativePayloadVerifier.StageAsync(paths, cancellationToken).ConfigureAwait(false);
            if (!staged.IsValid) throw new InvalidDataException("Staged TermWrap payload failed verification: " + string.Join(" ", staged.Errors));
            manifest = await RecordAsync(manifest, "payload-staged", cancellationToken).ConfigureAwait(false);
            Log($"payload staged: {paths.InstalledPayloadRoot}");

            List<LocalInstanceProfile> provisionedProfiles = [.. manifest.InstanceProfiles];
            for (int index = 0; index < provisionedProfiles.Count; index++)
            {
                LocalInstanceProfile provisioned = await profileProvisioner.ProvisionAsync(
                    provisionedProfiles[index],
                    repair,
                    cancellationToken).ConfigureAwait(false);
                provisionedProfiles[index] = provisioned;
                manifest = manifest with
                {
                    InstanceProfiles = [.. provisionedProfiles],
                    CompletedSteps = AddStep(manifest, $"{provisioned.Id}-profile-verified"),
                    UpdatedAtUtc = DateTimeOffset.UtcNow,
                };
                await journalStore.WriteAsync(manifest, cancellationToken).ConfigureAwait(false);
                Log($"{provisioned.Id}: account {provisioned.AccountName} ({provisioned.InstanceSid}) ready");
            }

            await firewall.InstallAsync(cancellationToken).ConfigureAwait(false);
            Log("firewall: loopback-only block rules installed");
            rdpCertificates.RemoveCertificatesWithMissingKeys(manifest.OriginalSystemState);
            IReadOnlyList<string> termServiceMismatches = repair
                ? RegistryStateJournal.FindApplyMismatches(mutations)
                : ["Fresh installation requires the owned Remote Desktop configuration."];
            bool termServiceRunning = repair && termService.IsRunning();
            if (repair && termServiceMismatches.Count > 0)
                throw new InvalidOperationException(RemoteDesktopOwnershipPolicy.EvaluateManagedConfiguration(termServiceMismatches)[0]);
            if (ShouldRestartTermService(repair, termServiceRunning))
            {
                manifest = await RecordAsync(manifest, "term-service-mutation-started", cancellationToken).ConfigureAwait(false);
                Log("termservice: applying RDP listener config and restarting TermService");
                termService.ApplyAndRestart(manifest.OriginalSystemState);
            }
            else
            {
                manifest = await RecordAsync(manifest, "term-service-restart-not-required", cancellationToken).ConfigureAwait(false);
            }
            FirewallIsolationVerification isolation = await firewall.VerifyLoopbackOnlyAsync(cancellationToken).ConfigureAwait(false);
            Log($"isolation: passed={isolation.Passed} {isolation.Problem}");
            if (!isolation.Passed)
            {
                if (FirewallIsolationManager.IsListenerStartupDelay(isolation))
                {
                    manifest = manifest with
                    {
                        State = LocalSessionState.Degraded,
                        CompletedSteps = AddStep(manifest, "windows-restart-required"),
                        UpdatedAtUtc = DateTimeOffset.UtcNow,
                    };
                    await journalStore.WriteAsync(manifest, cancellationToken).ConfigureAwait(false);
                    await statusStore.WriteAsync(new LocalSessionStatus
                    {
                        State = LocalSessionState.Degraded,
                        StatusCode = "windows-restart-required",
                        Detail = "Restart Windows once to finish starting the RDP listener, then run Repair.",
                        CompatibilityPassed = true,
                        LoopbackIsolationPassed = false,
                        PolicyVersion = InstanceProfilePolicy.CurrentVersion,
                        AppVersion = appVersion,
                        Problems = [isolation.Problem],
                    }, cancellationToken).ConfigureAwait(false);
                    return;
                }
                throw new InvalidOperationException($"Loopback-only RDP isolation could not be verified: {isolation.Problem}");
            }
            manifest = await RecordAsync(manifest, "loopback-isolation-verified", cancellationToken).ConfigureAwait(false);
            manifest = manifest with { State = LocalSessionState.Ready, UpdatedAtUtc = DateTimeOffset.UtcNow };
            await journalStore.WriteAsync(manifest, cancellationToken).ConfigureAwait(false);
            await WriteReadyAsync(statusStore, manifest, cancellationToken).ConfigureAwait(false);
            Log("ready");
        }
        catch (Exception setupError)
        {
            Log($"setup failed, rolling back: {setupError}");
            try
            {
                await RemoveInternalAsync(
                    manifest,
                    RemoteDesktopCleanupDisposition.RollbackPartialConfiguration,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception rollbackError)
            {
                Log($"rollback failed: {rollbackError}");
                await WriteRecoveryAsync(setupError, rollbackError, cancellationToken).ConfigureAwait(false);
                throw new AggregateException("Setup and rollback both failed.", setupError, rollbackError);
            }
            await statusStore.WriteAsync(new LocalSessionStatus
            {
                State = LocalSessionState.Absent,
                StatusCode = "setup-failed-rolled-back",
                Detail = "Setup failed and every recorded change was rolled back.",
                Problems = [setupError.Message],
            }, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    internal static Task WriteReadyAsync(
        LocalSessionStatusStore store,
        LocalSessionProvisioningManifest manifest,
        CancellationToken cancellationToken) =>
        store.WriteAsync(new LocalSessionStatus
        {
            State = LocalSessionState.Ready,
            StatusCode = "instance-manager-ready",
            Detail = $"{manifest.InstanceProfiles.Count} instance(s) configured.",
            CompatibilityPassed = true,
            LoopbackIsolationPassed = true,
            PolicyVersion = manifest.PolicyVersion,
            AppVersion = manifest.AppVersion,
        }, cancellationToken);

    public async Task RecordUnhandledFailureAsync(string verb, Exception error, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        ArgumentNullException.ThrowIfNull(error);
        LocalSessionStatus current = await statusStore.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (current.State is not (LocalSessionState.Installing or LocalSessionState.Removing)
            && current.Problems.Count > 0) return;

        LocalSessionStatus failed = current.State is LocalSessionState.Installing or LocalSessionState.Removing
            ? new LocalSessionStatus
            {
                State = File.Exists(paths.JournalPath) ? LocalSessionState.RecoveryRequired : LocalSessionState.Absent,
                StatusCode = "setup-helper-failed",
                Detail = "The setup helper stopped unexpectedly. Run Repair or Remove all.",
            }
            : current;
        await statusStore.WriteAsync(failed with { Problems = [$"{verb}: {error.Message}"], ObservedAtUtc = DateTimeOffset.UtcNow }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(CancellationToken cancellationToken)
    {
        EnsureElevated();
        LocalSessionProvisioningManifest? manifest = await journalStore.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (manifest is null)
        {
            Log("remove: no journal, nothing to do");
            await statusStore.WriteAsync(new LocalSessionStatus(), cancellationToken).ConfigureAwait(false);
            return;
        }
        RemoteDesktopCleanupDisposition cleanupDisposition;
        try
        {
            cleanupDisposition = InspectCleanupDisposition(manifest);
            Log($"remove: cleanup disposition {cleanupDisposition}");
        }
        catch (Exception ownershipError)
        {
            Log($"remove: ownership conflict: {ownershipError.Message}");
            await statusStore.WriteAsync(new LocalSessionStatus
            {
                State = LocalSessionState.Degraded,
                StatusCode = "rdp-ownership-conflict",
                Detail = "Another tool changed the RDP configuration. It will not be overwritten.",
                Problems = [ownershipError.Message],
            }, cancellationToken).ConfigureAwait(false);
            throw;
        }
        await statusStore.WriteAsync(new LocalSessionStatus { State = LocalSessionState.Removing, StatusCode = "removing", Detail = "Removing instances and restoring Windows." }, cancellationToken).ConfigureAwait(false);
        try
        {
            await RemoveInternalAsync(manifest, cleanupDisposition, cancellationToken).ConfigureAwait(false);
            Log("remove: complete");
        }
        catch (Exception error)
        {
            Log($"remove: incomplete: {error}");
            await statusStore.WriteAsync(new LocalSessionStatus { State = LocalSessionState.RecoveryRequired, StatusCode = "cleanup-incomplete", Detail = "Cleanup did not finish. Retry Remove all.", Problems = [error.Message] }, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private async Task RemoveInternalAsync(
        LocalSessionProvisioningManifest manifest,
        RemoteDesktopCleanupDisposition cleanupDisposition,
        CancellationToken cancellationToken)
    {
        List<string> failures = [];
        foreach (LocalInstanceProfile profile in manifest.InstanceProfiles)
            Attempt(failures, $"{profile.DisplayName} removal", () => profileProvisioner.Remove(profile));
        Attempt(failures, "control helper removal", () => { if (Directory.Exists(paths.ControlRoot)) Directory.Delete(paths.ControlRoot, recursive: true); });
        await AttemptAsync(failures, "firewall removal", () => firewall.RemoveAsync(cancellationToken)).ConfigureAwait(false);

        IReadOnlyList<string> registryMismatches;
        try { registryMismatches = RegistryStateJournal.FindRestoreMismatches(manifest.OriginalSystemState); }
        catch (Exception exception)
        {
            failures.Add($"registry inspection: {exception.Message}");
            registryMismatches = ["Registry state could not be inspected."];
        }
        bool termServiceRestored = false;
        if (cleanupDisposition is (RemoteDesktopCleanupDisposition.RestoreOwnedConfiguration
                or RemoteDesktopCleanupDisposition.RollbackPartialConfiguration)
            && RequiresTermServiceRestore(manifest, registryMismatches))
        {
            Attempt(failures, "registry restoration", () => RegistryStateJournal.Restore(manifest.OriginalSystemState));
            Attempt(failures, "TermService restart", termService.Restart);
            termServiceRestored = true;
        }
        Attempt(failures, "RDP certificate restoration", () => rdpCertificates.RestoreBaseline(manifest.OriginalSystemState));
        // TermWrap.dll stays loaded until TermService restarts on termsrv.dll; only delete it once that happened.
        if (termServiceRestored || !manifest.CompletedSteps.Contains("term-service-mutation-started", StringComparer.Ordinal))
            Attempt(failures, "installed payload removal", () => NativePayloadVerifier.RemoveInstalled(paths));
        try { failures.AddRange(cleanupVerifier.Inspect(manifest)); }
        catch (Exception exception) { failures.Add($"cleanup verification: {exception.Message}"); }
        if (failures.Count > 0) throw new LocalSessionCleanupException(failures.Distinct(StringComparer.Ordinal).ToArray());
        if (File.Exists(paths.JournalPath)) File.Delete(paths.JournalPath);
        await statusStore.WriteAsync(new LocalSessionStatus(), cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> FinalizeCompletedRollbackAsync(
        LocalSessionProvisioningManifest manifest,
        CancellationToken cancellationToken)
    {
        if (manifest.InstanceProfiles.Count > 0) return false;
        IReadOnlyList<string> unresolved;
        try { unresolved = cleanupVerifier.Inspect(manifest); }
        catch { return false; }
        if (unresolved.Count > 0) return false;

        if (File.Exists(paths.JournalPath)) File.Delete(paths.JournalPath);
        await statusStore.WriteAsync(new LocalSessionStatus(), cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal static bool RequiresTermServiceRestore(
        LocalSessionProvisioningManifest manifest,
        IReadOnlyList<string> registryMismatches) =>
        manifest.CompletedSteps.Contains("term-service-mutation-started", StringComparer.Ordinal)
        || manifest.CompletedSteps.Contains("loopback-isolation-verified", StringComparer.Ordinal)
        || registryMismatches.Count > 0;

    internal static bool ShouldRestartTermService(bool repair, bool serviceRunning) =>
        !repair || !serviceRunning;

    private RemoteDesktopCleanupDisposition InspectCleanupDisposition(LocalSessionProvisioningManifest manifest)
    {
        bool mutationStarted = manifest.CompletedSteps.Contains("term-service-mutation-started", StringComparer.Ordinal)
            || manifest.CompletedSteps.Contains("loopback-isolation-verified", StringComparer.Ordinal);
        return RemoteDesktopOwnershipPolicy.EvaluateCleanup(
            mutationStarted,
            RegistryStateJournal.FindApplyMismatches(termService.GetMutations()),
            RegistryStateJournal.FindRestoreMismatches(manifest.OriginalSystemState));
    }

    private void Attempt(List<string> failures, string step, Action action)
    {
        try { action(); Log($"cleanup ok: {step}"); }
        catch (Exception exception) { failures.Add($"{step}: {exception.Message}"); Log($"cleanup failed: {step}: {exception}"); }
    }

    private async Task AttemptAsync(List<string> failures, string step, Func<Task> action)
    {
        try { await action().ConfigureAwait(false); Log($"cleanup ok: {step}"); }
        catch (Exception exception) { failures.Add($"{step}: {exception.Message}"); Log($"cleanup failed: {step}: {exception}"); }
    }

    private async Task<LocalSessionProvisioningManifest> RecordAsync(LocalSessionProvisioningManifest manifest, string step, CancellationToken cancellationToken)
    {
        manifest = manifest with { CompletedSteps = AddStep(manifest, step), UpdatedAtUtc = DateTimeOffset.UtcNow };
        await journalStore.WriteAsync(manifest, cancellationToken).ConfigureAwait(false);
        return manifest;
    }

    private void Log(string message) => log?.Write(message);

    private static IReadOnlyList<string> AddStep(LocalSessionProvisioningManifest manifest, string step) => manifest.CompletedSteps.Contains(step, StringComparer.Ordinal) ? manifest.CompletedSteps : [.. manifest.CompletedSteps, step];

    internal static void EnsureElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("This action must run from the elevated setup helper.");
    }

    private Task WriteRecoveryAsync(Exception setup, Exception rollback, CancellationToken cancellationToken) =>
        statusStore.WriteAsync(new LocalSessionStatus { State = LocalSessionState.RecoveryRequired, StatusCode = "rollback-incomplete", Detail = "Setup failed and cleanup needs a retry. Run Remove all.", Problems = [setup.Message, rollback.Message] }, cancellationToken);
}
