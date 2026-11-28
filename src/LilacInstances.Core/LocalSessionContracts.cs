namespace LilacInstances.Core;

/// <summary>One managed Windows account with its own loopback RDP endpoint.</summary>
public sealed record LocalInstanceProfile
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string AccountName { get; init; } = string.Empty;
    public string InstanceSid { get; init; } = string.Empty;
    public int Slot { get; init; }
    public string LoopbackAddress { get; init; } = string.Empty;
}

public enum LocalSessionState
{
    Absent,
    Installing,
    Ready,
    Degraded,
    Removing,
    RecoveryRequired,
}

/// <summary>Mutable health record written by the setup helper and read by the app/CLI.</summary>
public sealed record LocalSessionStatus
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public LocalSessionState State { get; init; } = LocalSessionState.Absent;
    public string StatusCode { get; init; } = "absent";
    public string Detail { get; init; } = "Instance manager is not set up.";
    public bool CompatibilityPassed { get; init; }
    public bool LoopbackIsolationPassed { get; init; }
    public string PolicyVersion { get; init; } = string.Empty;
    public string AppVersion { get; init; } = string.Empty;
    public DateTimeOffset ObservedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<string> Problems { get; init; } = [];

    public bool CanOpenInteractiveSession =>
        State is LocalSessionState.Ready or LocalSessionState.Degraded
        && CompatibilityPassed
        && LoopbackIsolationPassed;
}

public sealed record NativePayloadFile(string RelativePath, long Size, string Sha256);

public sealed record LocalSessionCompatibilityEvidence
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string ProbeVersion { get; init; } = "termwrap-self-scan-v3";
    public string OsBuild { get; init; } = string.Empty;
    public string Architecture { get; init; } = string.Empty;
    public string TermServiceSha256 { get; init; } = string.Empty;
    public string TermWrapSha256 { get; init; } = string.Empty;
    public bool RequiredPatchesPassed { get; init; }
    public IReadOnlyList<string> RequiredPatchDiagnostics { get; init; } = [];
    public IReadOnlyList<string> AdvisoryDiagnostics { get; init; } = [];
    public DateTimeOffset ObservedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record LocalSessionCompatibilityResult
{
    public bool IsCompatible { get; init; }
    public bool UsedCachedEvidence { get; init; }
    public string OsBuild { get; init; } = string.Empty;
    public string TermServiceSha256 { get; init; } = string.Empty;
    public string TermWrapSha256 { get; init; } = string.Empty;
    public LocalSessionCompatibilityEvidence? Evidence { get; init; }
    public IReadOnlyList<string> Problems { get; init; } = [];
}

public sealed record OwnedSessionResource(string Kind, string Identifier);

public sealed record OriginalSystemValue(
    string Kind,
    string Identifier,
    bool Existed,
    string? ValueType,
    string? EncodedValue);

/// <summary>
/// Rollback journal. Records every Windows value changed by setup so removal can restore it exactly.
/// </summary>
public sealed record LocalSessionProvisioningManifest
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public Guid OperationId { get; init; } = Guid.NewGuid();
    public LocalSessionState State { get; init; } = LocalSessionState.Absent;
    public IReadOnlyList<LocalInstanceProfile> InstanceProfiles { get; init; } = [];
    public string OsBuild { get; init; } = string.Empty;
    public string AppVersion { get; init; } = string.Empty;
    public string PolicyVersion { get; init; } = string.Empty;
    public string NativePayloadVersion { get; init; } = string.Empty;
    public LocalSessionCompatibilityEvidence? CompatibilityEvidence { get; init; }
    public IReadOnlyList<NativePayloadFile> NativePayload { get; init; } = [];
    public IReadOnlyList<OwnedSessionResource> OwnedResources { get; init; } = [];
    public IReadOnlyList<OriginalSystemValue> OriginalSystemState { get; init; } = [];
    public IReadOnlyList<string> CompletedSteps { get; init; } = [];
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}
