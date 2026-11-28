using LilacInstances.Core;

namespace LilacInstances.Windows;

public sealed class LocalSessionStatusStore(LocalSessionPaths paths)
{
    public async Task<LocalSessionStatus> ReadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await AtomicJsonFile.ReadAsync<LocalSessionStatus>(paths.StatusPath, cancellationToken)
                    .ConfigureAwait(false)
                ?? new LocalSessionStatus();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new LocalSessionStatus
            {
                State = LocalSessionState.RecoveryRequired,
                StatusCode = "status-unreadable",
                Detail = "The instance manager status file could not be read.",
                Problems = [exception.Message],
            };
        }
    }

    public Task WriteAsync(LocalSessionStatus status, CancellationToken cancellationToken = default) =>
        AtomicJsonFile.WriteAsync(paths.StatusPath, status, cancellationToken);
}

public sealed class ProvisioningJournalStore(LocalSessionPaths paths)
{
    public async Task<LocalSessionProvisioningManifest?> ReadAsync(CancellationToken cancellationToken = default)
    {
        LocalSessionProvisioningManifest? manifest = await AtomicJsonFile
            .ReadAsync<LocalSessionProvisioningManifest>(paths.JournalPath, cancellationToken)
            .ConfigureAwait(false);
        if (manifest is null) return null;
        LocalSessionValidationResult validation = LocalSessionValidation.Validate(manifest);
        if (!validation.IsValid) throw new InvalidDataException(string.Join(" ", validation.Errors));
        return manifest;
    }

    public Task WriteAsync(LocalSessionProvisioningManifest manifest, CancellationToken cancellationToken = default)
    {
        LocalSessionValidationResult validation = LocalSessionValidation.Validate(manifest);
        if (!validation.IsValid) throw new InvalidDataException(string.Join(" ", validation.Errors));
        return AtomicJsonFile.WriteAsync(paths.JournalPath, manifest, cancellationToken);
    }
}
