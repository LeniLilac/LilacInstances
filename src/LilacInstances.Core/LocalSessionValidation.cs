namespace LilacInstances.Core;

public sealed record LocalSessionValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public static LocalSessionValidationResult Success { get; } = new(true, []);
}

public static class LocalSessionValidation
{
    public const string AccountPrefix = "LilacInstance";

    public static LocalSessionValidationResult Validate(LocalSessionProvisioningManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        List<string> errors = [];
        if (manifest.SchemaVersion != LocalSessionProvisioningManifest.CurrentSchemaVersion)
            errors.Add("Unsupported provisioning manifest schema.");
        if (manifest.InstanceProfiles.Count > LocalSessionSetupVerbPolicy.MaxInstances)
            errors.Add("Too many instances are configured.");
        if (manifest.InstanceProfiles.GroupBy(profile => profile.Id, StringComparer.Ordinal).Any(group => group.Count() > 1))
            errors.Add("Instance identifiers are not unique.");
        if (manifest.InstanceProfiles.GroupBy(profile => profile.AccountName, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            errors.Add("Instance account names are not unique.");
        if (manifest.InstanceProfiles.GroupBy(profile => profile.Slot).Any(group => group.Count() > 1))
            errors.Add("Instance slots are not unique.");
        foreach (LocalInstanceProfile profile in manifest.InstanceProfiles)
            ValidateInstanceProfile(profile, allowMissingSid: manifest.State == LocalSessionState.Installing, errors);
        if (manifest.NativePayload.GroupBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            errors.Add("Native payload contains duplicate paths.");
        foreach (NativePayloadFile file in manifest.NativePayload)
        {
            if (!IsSafeRelativePath(file.RelativePath)) errors.Add($"Unsafe payload path: {file.RelativePath}");
            if (file.Size <= 0) errors.Add($"Invalid payload size: {file.RelativePath}");
            if (!IsSha256(file.Sha256)) errors.Add($"Invalid payload hash: {file.RelativePath}");
        }
        ValidateOriginalSystemState(manifest.OriginalSystemState, errors);
        if (manifest.CompatibilityEvidence is { } evidence)
        {
            if (evidence.SchemaVersion != LocalSessionCompatibilityEvidence.CurrentSchemaVersion)
                errors.Add("Unsupported native compatibility evidence schema.");
            if (string.IsNullOrWhiteSpace(evidence.ProbeVersion)) errors.Add("Compatibility evidence has no probe version.");
            if (string.IsNullOrWhiteSpace(evidence.OsBuild)) errors.Add("Compatibility evidence has no OS build identity.");
            if (!string.Equals(evidence.Architecture, "X64", StringComparison.Ordinal))
                errors.Add("Compatibility evidence has an unsupported architecture.");
            if (!IsSha256(evidence.TermServiceSha256)) errors.Add("Compatibility evidence has an invalid TermService hash.");
            if (!IsSha256(evidence.TermWrapSha256)) errors.Add("Compatibility evidence has an invalid TermWrap hash.");
            if (!evidence.RequiredPatchesPassed || evidence.RequiredPatchDiagnostics.Count > 0)
                errors.Add("Compatibility evidence does not prove every required native patch.");
        }
        return Result(errors);
    }

    public static LocalSessionValidationResult Validate(InstanceProfilePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        List<string> errors = [];
        if (!string.Equals(policy.Version, InstanceProfilePolicy.CurrentVersion, StringComparison.Ordinal))
            errors.Add("Unsupported instance policy version.");
        if (policy.RegistryRules
            .GroupBy(rule => $"{rule.RelativeKey}|{rule.ValueName}", StringComparer.OrdinalIgnoreCase)
            .Any(group => group.Count() > 1))
        {
            errors.Add("Instance registry policy contains duplicates.");
        }
        foreach (InstanceRegistryRule rule in policy.RegistryRules)
        {
            if (rule.RelativeKey.StartsWith("HKEY_", StringComparison.OrdinalIgnoreCase))
                errors.Add("Instance policy registry paths must be relative to the instance hive.");
            if (!rule.DeleteWhenPresent && rule.ValueKind is not ("DWord" or "String"))
                errors.Add($"Instance policy has an unsupported value kind: {rule.ValueKind}.");
        }
        return Result(errors);
    }

    public static bool IsTransitionAllowed(LocalSessionState from, LocalSessionState to) => (from, to) switch
    {
        (LocalSessionState.Absent, LocalSessionState.Installing) => true,
        (LocalSessionState.Installing, LocalSessionState.Ready or LocalSessionState.Degraded or LocalSessionState.RecoveryRequired) => true,
        (LocalSessionState.Ready, LocalSessionState.Degraded or LocalSessionState.Removing) => true,
        (LocalSessionState.Degraded, LocalSessionState.Ready or LocalSessionState.Installing or LocalSessionState.Removing or LocalSessionState.RecoveryRequired) => true,
        (LocalSessionState.RecoveryRequired, LocalSessionState.Installing or LocalSessionState.Removing) => true,
        (LocalSessionState.Removing, LocalSessionState.Absent or LocalSessionState.RecoveryRequired) => true,
        _ => from == to,
    };

    /// <summary>
    /// If the status says Installing/Removing but no helper is running, the helper crashed or was killed.
    /// </summary>
    public static LocalSessionStatus ReconcileInterruptedOperation(
        LocalSessionStatus status,
        bool journalExists,
        bool helperActive)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (helperActive || status.State is not (LocalSessionState.Installing or LocalSessionState.Removing)) return status;
        return status with
        {
            State = journalExists ? LocalSessionState.RecoveryRequired : LocalSessionState.Absent,
            StatusCode = "setup-interrupted",
            Detail = journalExists
                ? "Setup was interrupted after Windows changes were recorded. Run Repair or Remove all."
                : "Setup was interrupted before Windows was changed. Set up can be retried.",
            Problems = status.Problems.Count > 0
                ? status.Problems
                : ["The elevated setup helper is no longer running."],
            ObservedAtUtc = DateTimeOffset.UtcNow,
        };
    }

    public static bool IsSid(string value)
    {
        string[] parts = value.Split('-');
        return parts.Length >= 3
            && string.Equals(parts[0], "S", StringComparison.Ordinal)
            && string.Equals(parts[1], "1", StringComparison.Ordinal)
            && parts.Skip(2).All(part => part.Length > 0 && part.All(char.IsDigit));
    }

    private static LocalSessionValidationResult Result(List<string> errors) =>
        errors.Count == 0 ? LocalSessionValidationResult.Success : new(false, errors);

    private static void ValidateOriginalSystemState(
        IReadOnlyList<OriginalSystemValue> originals,
        List<string> errors)
    {
        if (originals.Count > 100) errors.Add("Original system-state journal is too large.");
        OriginalSystemValue[] certificates =
        [.. originals.Where(item => string.Equals(item.Kind, "rdp-certificate", StringComparison.Ordinal))];
        int baselineMarkers = originals.Count(item =>
            string.Equals(item.Kind, "rdp-certificate-baseline", StringComparison.Ordinal));
        if (baselineMarkers > 1 || certificates.Length > 0 && baselineMarkers != 1)
            errors.Add("RDP certificate baseline marker is invalid.");
        if (certificates.GroupBy(item => item.Identifier, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            errors.Add("RDP certificate baseline contains duplicate thumbprints.");
        foreach (OriginalSystemValue certificate in certificates)
        {
            if (!certificate.Existed || certificate.Identifier.Length != 40 || !certificate.Identifier.All(Uri.IsHexDigit))
                errors.Add("RDP certificate baseline contains an invalid thumbprint.");
            if (certificate.ValueType is not ("x509-der-private-key-usable" or "x509-der-private-key-missing"))
                errors.Add("RDP certificate baseline contains an invalid private-key state.");
            try
            {
                byte[] encoded = Convert.FromBase64String(certificate.EncodedValue ?? string.Empty);
                if (encoded.Length is < 1 or > 65_536)
                    errors.Add("RDP certificate baseline contains invalid certificate data.");
            }
            catch (FormatException)
            {
                errors.Add("RDP certificate baseline contains invalid certificate data.");
            }
        }
    }

    private static bool IsSha256(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);

    private static void ValidateInstanceProfile(LocalInstanceProfile profile, bool allowMissingSid, List<string> errors)
    {
        if (!LocalSessionSetupVerbPolicy.IsProfileId(profile.Id))
            errors.Add("Instance identifier is invalid.");
        if (profile.DisplayName.Length is < 1 or > 40 || profile.DisplayName.Any(char.IsControl))
            errors.Add($"Instance {profile.Id} has an invalid display name.");
        if (profile.AccountName.Length is < 1 or > 20 ||
            !profile.AccountName.StartsWith(AccountPrefix, StringComparison.Ordinal) ||
            !profile.AccountName.All(char.IsAsciiLetterOrDigit))
            errors.Add($"Instance {profile.Id} has an account name this tool does not own.");
        if ((!allowMissingSid || profile.InstanceSid.Length > 0) && !IsSid(profile.InstanceSid))
            errors.Add($"Instance {profile.Id} has an invalid SID.");
        if (profile.Slot is < 1 or > LocalSessionSetupVerbPolicy.MaxInstances) errors.Add($"Instance {profile.Id} has an invalid slot.");
        if (!string.Equals(profile.LoopbackAddress, $"127.0.0.{profile.Slot + 1}", StringComparison.Ordinal))
            errors.Add($"Instance {profile.Id} has an invalid loopback address.");
    }

    private static bool IsSafeRelativePath(string value) =>
        value.Length > 0
        && !Path.IsPathRooted(value)
        && !value.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains("..", StringComparer.Ordinal);
}
