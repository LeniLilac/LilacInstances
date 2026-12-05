using LilacInstances.Core;
using LilacInstances.Windows;

namespace LilacInstances.Tests;

public sealed class InstanceContractTests
{
    [Theory]
    [InlineData("install")]
    [InlineData("repair")]
    [InlineData("remove")]
    [InlineData("add")]
    public void Setup_helper_accepts_machine_verbs(string verb) =>
        Assert.True(LocalSessionSetupVerbPolicy.AreArgumentsAllowed([verb]));

    [Theory]
    [InlineData("remove-profile")]
    [InlineData("signout-profile")]
    [InlineData("powershell")]
    [InlineData("")]
    public void Setup_helper_rejects_bare_or_unknown_verbs(string verb) =>
        Assert.False(LocalSessionSetupVerbPolicy.AreArgumentsAllowed([verb]));

    [Theory]
    [InlineData("remove-profile", "instance-3", true)]
    [InlineData("signout-profile", "instance-16", true)]
    [InlineData("remove-profile", "..\evil", false)]
    [InlineData("remove-profile", "a b", false)]
    [InlineData("install", "instance-1", false)]
    public void Setup_helper_bounds_profile_arguments(string verb, string id, bool allowed) =>
        Assert.Equal(allowed, LocalSessionSetupVerbPolicy.AreArgumentsAllowed([verb, id]));

    [Theory]
    [InlineData(1, "instance-1", "LilacInstance1", "127.0.0.2")]
    [InlineData(2, "instance-2", "LilacInstance2", "127.0.0.3")]
    [InlineData(16, "instance-16", "LilacInstance16", "127.0.0.17")]
    public void Each_slot_gets_a_distinct_account_and_loopback_endpoint(int slot, string id, string account, string address)
    {
        LocalInstanceProfile profile = LocalInstanceProfileProvisioner.Create(slot);
        Assert.Equal(id, profile.Id);
        Assert.Equal(account, profile.AccountName);
        Assert.Equal(address, profile.LoopbackAddress);
        Assert.True(profile.AccountName.Length <= 20, "Windows local account names are limited to 20 characters.");
    }

    [Fact]
    public void Slot_outside_range_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalInstanceProfileProvisioner.Create(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalInstanceProfileProvisioner.Create(17));
    }

    [Fact]
    public void Manifest_rejects_duplicate_or_foreign_profiles()
    {
        LocalInstanceProfile one = LocalInstanceProfileProvisioner.Create(1) with { InstanceSid = "S-1-5-21-1-2-3-1001" };
        LocalSessionProvisioningManifest duplicate = new() { State = LocalSessionState.Ready, InstanceProfiles = [one, one] };
        Assert.False(LocalSessionValidation.Validate(duplicate).IsValid);

        LocalSessionProvisioningManifest foreign = new()
        {
            State = LocalSessionState.Ready,
            InstanceProfiles = [one with { AccountName = "Administrator" }],
        };
        Assert.False(LocalSessionValidation.Validate(foreign).IsValid);

        LocalSessionProvisioningManifest valid = new() { State = LocalSessionState.Ready, InstanceProfiles = [one] };
        Assert.True(LocalSessionValidation.Validate(valid).IsValid);
    }

    [Fact]
    public void Pending_profile_may_lack_a_sid_only_while_installing()
    {
        LocalInstanceProfile pending = LocalInstanceProfileProvisioner.Create(2);
        Assert.True(LocalSessionValidation.Validate(new LocalSessionProvisioningManifest { State = LocalSessionState.Installing, InstanceProfiles = [pending] }).IsValid);
        Assert.False(LocalSessionValidation.Validate(new LocalSessionProvisioningManifest { State = LocalSessionState.Ready, InstanceProfiles = [pending] }).IsValid);
    }

    [Fact]
    public void Instance_policy_passes_its_own_validation()
    {
        Assert.True(LocalSessionValidation.Validate(new InstanceProfilePolicy()).IsValid);
    }

    [Fact]
    public void State_machine_rejects_skipping_installation()
    {
        Assert.False(LocalSessionValidation.IsTransitionAllowed(LocalSessionState.Absent, LocalSessionState.Ready));
        Assert.True(LocalSessionValidation.IsTransitionAllowed(LocalSessionState.Absent, LocalSessionState.Installing));
    }

    [Theory]
    [InlineData(true, LocalSessionState.RecoveryRequired)]
    [InlineData(false, LocalSessionState.Absent)]
    public void Interrupted_setup_is_reconciled_from_journal_presence(bool journalExists, LocalSessionState expected)
    {
        LocalSessionStatus installing = new() { State = LocalSessionState.Installing };
        Assert.Equal(expected, LocalSessionValidation.ReconcileInterruptedOperation(installing, journalExists, helperActive: false).State);
        Assert.Same(installing, LocalSessionValidation.ReconcileInterruptedOperation(installing, journalExists, helperActive: true));
    }

    [Fact]
    public void Rdp_profile_targets_only_the_instance_loopback_endpoint_without_redirection()
    {
        LocalInstanceProfile profile = LocalInstanceProfileProvisioner.Create(3);
        string rdp = InstanceManagerClient.CreateRdpProfileContent(profile, new InstanceDisplaySize(1366, 768));
        Assert.Contains($"full address:s:127.0.0.4:{TermServiceConfigurationManager.LocalPort}", rdp);
        Assert.Contains("desktopwidth:i:1366", rdp);
        Assert.Contains("desktopheight:i:768", rdp);
        Assert.Contains("redirectclipboard:i:0", rdp);
        Assert.Contains("drivestoredirect:s:", rdp);
        Assert.Contains("audiomode:i:0", rdp);
        Assert.DoesNotContain("audioqualitymode", rdp);
        Assert.DoesNotContain("password", rdp, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rdp_profile_rejects_non_loopback_destinations()
    {
        LocalInstanceProfile profile = LocalInstanceProfileProvisioner.Create(1) with { LoopbackAddress = "10.0.0.5" };
        Assert.Throws<InvalidDataException>(() => InstanceManagerClient.CreateRdpProfileContent(profile, InstanceDisplaySize.Default));
    }

    [Fact]
    public void Display_size_falls_back_to_default_when_unset_or_invalid()
    {
        InstanceUserSettings settings = new();
        settings.DisplaySizes["instance-2"] = new InstanceDisplaySize(10, 10);
        Assert.Equal(InstanceDisplaySize.Default, settings.SizeFor("instance-1"));
        Assert.Equal(InstanceDisplaySize.Default, settings.SizeFor("instance-2"));
    }

    [Fact]
    public void Termservice_points_at_the_admin_only_installed_payload()
    {
        LocalSessionPaths paths = LocalSessionPaths.CreateDefault(AppContext.BaseDirectory);
        RegistryMutation serviceDll = new TermServiceConfigurationManager(paths).GetMutations().Single(item => item.ValueName == "ServiceDll");
        Assert.Equal(paths.TermWrapPath, serviceDll.Value);
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), paths.TermWrapPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Cleanup_skips_termservice_restore_when_setup_never_touched_it()
    {
        LocalSessionProvisioningManifest manifest = new() { CompletedSteps = ["native-preflight-passed"] };
        Assert.False(LocalSessionProvisioner.RequiresTermServiceRestore(manifest, []));
        Assert.True(LocalSessionProvisioner.RequiresTermServiceRestore(manifest with { CompletedSteps = ["term-service-mutation-started"] }, []));
    }

    [Fact]
    public void Firewall_scope_excludes_only_the_local_client_address()
    {
        Assert.Contains("127.0.0.2-255.255.255.255", FirewallIsolationManager.ExternalRemoteAddresses);
        Assert.Contains("0.0.0.0-127.0.0.0", FirewallIsolationManager.ExternalRemoteAddresses);
    }
}
