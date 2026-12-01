using MAM.Application.Processing;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
}

static ProcessingJobSnapshot Job(Guid asset, string profile, int attempt = 1) =>
    new(Guid.NewGuid(), asset, profile, 1, ProcessingJobState.Leased, attempt,
        "same-asset-acceptance", DateTimeOffset.UtcNow.AddMinutes(2),
        DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow, null);

var assetId = Guid.NewGuid();
var otherAsset = Guid.NewGuid();
var independent = new[]
{
    Job(assetId, BuiltInProcessingProfiles.Inspect),
    Job(assetId, BuiltInProcessingProfiles.VideoProxy),
    Job(assetId, BuiltInProcessingProfiles.TranscriptText),
    Job(assetId, BuiltInProcessingProfiles.ImagePreview)
};
var dependent = Job(assetId, BuiltInProcessingProfiles.VisualSegments);
var unrelated = Job(otherAsset, BuiltInProcessingProfiles.AudioPreview);
var pending = new List<ProcessingJobSnapshot>(independent.Skip(1)) { dependent, unrelated };
var started = new HashSet<Guid>();
var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var leaseCalls = 0;
var parallel = SameAssetProcessingBatch.RunAsync(
    independent[0], 4,
    (requestedAsset, excluded) =>
    {
        leaseCalls++;
        Assert(requestedAsset == assetId, "lease must request the same asset");
        var candidate = pending.FirstOrDefault(job => job.AssetId == requestedAsset &&
            SameAssetProcessingBatch.CanRunInParallel(job.ProfileId) &&
            !excluded.Contains(job.ProfileId, StringComparer.OrdinalIgnoreCase));
        if (candidate is not null) pending.Remove(candidate);
        return Task.FromResult(candidate);
    },
    async job =>
    {
        Assert(started.Add(job.JobId), "no leased job can execute twice");
        await gate.Task;
        return job.JobId != independent[2].JobId;
    });

Assert(!parallel.IsCompleted, "four profiles should start without awaiting first completion");
Assert(started.Count == 4, "all four independent profiles must start in the same batch");
Assert(started.SetEquals(independent.Select(j => j.JobId)), "batch must have exactly this asset's independent profiles");
Assert(pending.Contains(dependent), "dependent visual segments must remain queued until transcript finishes");
Assert(pending.Contains(unrelated), "other assets must remain queued");
gate.SetResult();
var result = await parallel.WaitAsync(TimeSpan.FromSeconds(10));
Assert(result.AssetId == assetId && result.JobCount == 4 && result.FailedJobCount == 1, "failure of a sibling must not cancel other jobs");
Assert(result.LeaseError is null, "normal same-asset batch must have no lease error");
Console.WriteLine("PASS: four independent profiles start concurrently for one asset; failed sibling isolated");

var sequentialLeases = 0;
var sequential = await SameAssetProcessingBatch.RunAsync(independent[0], 1,
    (_, _) => { sequentialLeases++; return Task.FromResult<ProcessingJobSnapshot?>(independent[1]); },
    _ => Task.FromResult(true));
Assert(sequential.JobCount == 1 && sequentialLeases == 0, "configuration cap=1 restores single-job processing");
Console.WriteLine("PASS: sequential mode cap 1");

var dependentLeases = 0;
var dependentResult = await SameAssetProcessingBatch.RunAsync(dependent, 4,
    (_, _) => { dependentLeases++; return Task.FromResult<ProcessingJobSnapshot?>(independent[1]); },
    _ => Task.FromResult(true));
Assert(dependentResult.JobCount == 1 && dependentLeases == 0, "visual dependency job must not start siblings");
Assert(!SameAssetProcessingBatch.CanRunInParallel(BuiltInProcessingProfiles.VisualIndex), "visual index must be deferred");
Console.WriteLine("PASS: visual dependency jobs excluded from parallel batching");

var executedFirst = false;
var fault = await SameAssetProcessingBatch.RunAsync(independent[0], 4,
    (_, _) => throw new InvalidOperationException("simulated SQL lease failure"),
    _ => { executedFirst = true; return Task.FromResult(true); });
Assert(executedFirst && fault.JobCount == 1 &&
    fault.LeaseError is InvalidOperationException, "lease failure must not abandon first leased job");
Console.WriteLine("PASS: sibling leasing failure preserves first job execution");

var invalid = await SameAssetProcessingBatch.RunAsync(independent[0], 4,
    (_, _) => Task.FromResult<ProcessingJobSnapshot?>(unrelated),
    _ => Task.FromResult(true));
Assert(invalid.JobCount == 1 && invalid.LeaseError is InvalidOperationException,
    "wrong asset returned by lease must fail closed");
Console.WriteLine("PASS: cross-asset lease contract fail closed");

Console.WriteLine("SAME-ASSET PARALLEL ACCEPTANCE: SUCCESS");
