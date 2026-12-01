using MAM.Application.Processing;

/// <summary>
/// Processes independent profiles of one asset together. Never batches another asset or
/// dependency-dependent visual operations. SQL leases remain the authoritative exclusivity gate.
/// </summary>
public static class SameAssetProcessingBatch
{
    private static readonly HashSet<string> IndependentProfiles = new(StringComparer.OrdinalIgnoreCase)
    {
        BuiltInProcessingProfiles.Inspect,
        BuiltInProcessingProfiles.VideoProxy,
        BuiltInProcessingProfiles.ImagePreview,
        BuiltInProcessingProfiles.AudioPreview,
        BuiltInProcessingProfiles.PdfInline,
        BuiltInProcessingProfiles.OcrText,
        BuiltInProcessingProfiles.TranscriptText
    };

    public static bool CanRunInParallel(string profileId) => IndependentProfiles.Contains(profileId);

    public static async Task<SameAssetBatchResult> RunAsync(
        ProcessingJobSnapshot first,
        int maxIndependentProfiles,
        Func<Guid, IReadOnlyCollection<string>, Task<ProcessingJobSnapshot?>> leaseSibling,
        Func<ProcessingJobSnapshot, Task<bool>> execute)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(leaseSibling);
        ArgumentNullException.ThrowIfNull(execute);

        // Start the first leased job immediately; a transient SQL fault while leasing
        // siblings must not abandon the first lease without an active heartbeat.
        var tasks = new List<Task<bool>> { execute(first) };
        var profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { first.ProfileId };
        Exception? leaseError = null;

        if (CanRunInParallel(first.ProfileId))
        {
            for (var index = 1; index < Math.Clamp(maxIndependentProfiles, 1, 4); index++)
            {
                ProcessingJobSnapshot? sibling;
                try
                {
                    sibling = await leaseSibling(first.AssetId, profiles.ToArray());
                }
                catch (Exception ex)
                {
                    leaseError = ex;
                    break;
                }

                if (sibling is null) break;

                // A SQL lease was committed for this job. Refuse an unexpected asset or
                // dependent profile rather than silently running the wrong parallel batch.
                // The lease will become recoverable via the existing stale-lease policy.
                if (sibling.AssetId != first.AssetId ||
                    !CanRunInParallel(sibling.ProfileId) ||
                    !profiles.Add(sibling.ProfileId))
                {
                    leaseError = new InvalidOperationException(
                        "Asset-parallel lease returned a different asset, duplicate profile or dependent job.");
                    break;
                }

                tasks.Add(execute(sibling));
            }
        }

        // Task.WhenAll waits for every started job even when one fails. Per-job handlers
        // keep each job's result and retry policy independent.
        var results = await Task.WhenAll(tasks);
        return new SameAssetBatchResult(first.AssetId, tasks.Count, results.Count(ok => !ok), leaseError);
    }
}

public sealed record SameAssetBatchResult(Guid AssetId, int JobCount, int FailedJobCount, Exception? LeaseError);
