using System.Text.Json;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using MAM.Application.Diagnostics;
using MAM.Application.Discovery;
using MAM.Application.Processing;
using MAM.Infrastructure.Auditing;
using MAM.Infrastructure.Catalog;
using MAM.Infrastructure.Configuration;
using MAM.Infrastructure.Discovery;
using MAM.Infrastructure.Processing;
using MAM.Infrastructure.Protection;
using MAM.Infrastructure.Secrets;
using MAM.Infrastructure.Storage;
using Microsoft.Data.SqlClient;

Console.OutputEncoding = new System.Text.UTF8Encoding(false);

var configPath = Environment.GetEnvironmentVariable("MAM_CONFIG_PATH")
                 ?? Path.Combine(AppContext.BaseDirectory, "appsettings.Foundation.json");
var settings = MamSettingsLoader.Load(configPath);
var build = BuildInfo.Current.WithEnvironment(settings.Environment.Name);
var runtimeInspector = new RuntimeInspectorLog("MAM.Worker", build);
runtimeInspector.Write(new RuntimeDiagnosticEvent(
    "Information", "process-start",
    $"MAM.Worker started. Runtime inspector log root: {runtimeInspector.RootPath}",
    Metadata: new Dictionary<string, string?> { ["logRoot"] = runtimeInspector.RootPath }));
var workerId = Environment.GetEnvironmentVariable("MAM_WORKER_ID")?.Trim();
if (string.IsNullOrWhiteSpace(workerId)) workerId = $"{Environment.MachineName}-{Environment.ProcessId}";

var legacyCrashAfterProcessingLease = args.Contains("--crash-after-lease", StringComparer.OrdinalIgnoreCase);
var crashAfterBackupLease = args.Contains("--crash-after-backup-lease", StringComparer.OrdinalIgnoreCase);
var backupOnly = args.Contains("--backup-only", StringComparer.OrdinalIgnoreCase);
var processingOnly = args.Contains("--processing-only", StringComparer.OrdinalIgnoreCase);
var once = legacyCrashAfterProcessingLease || crashAfterBackupLease || args.Contains("--once", StringComparer.OrdinalIgnoreCase);

var resolver = new EnvironmentSecretResolver();
if (!resolver.TryResolve(settings.Database.ConnectionStringSecretRef, out var connectionString))
{
    var correlationId = Guid.NewGuid().ToString("N");
    runtimeInspector.Write(new RuntimeDiagnosticEvent(
        "Error", "worker-startup-database-secret",
        "SQL Server secret is not resolved.",
        CorrelationId: correlationId));
    Console.Error.WriteLine(JsonSerializer.Serialize(new { service = "MAM.Worker", phase = "P12", status = "Degraded", correlationId, detail = "SQL Server secret is not resolved." }));
    Environment.ExitCode = 2;
    return;
}

var connections = new SqlServerConnectionFactory(connectionString, settings.Database.CommandTimeoutSeconds, settings.Database.EnableRetryOnFailure);
var audit = new SqlServerAuditSink(connections);
var primary = new FileSystemStorageObjectStore(settings.Storage.Primary);
var discovery = new SqlServerDiscoveryService(connections, audit);
var processing = new SqlServerMediaProcessingService(connections, primary, audit, settings);
var visualProvider = new LocalImageVisualEmbeddingProvider();
var visual = new SqlServerVisualSearchService(connections, primary, visualProvider, settings);
var visualProcessing = new SqlServerVisualProcessingExecutor(connections, primary, audit, processing, discovery, visual);
var ocr = new SqlServerOcrProcessingExecutor(connections, primary, audit, settings, processing);
var transcript = new SqlServerTranscriptProcessingExecutor(connections, primary, audit, processing, discovery);
var document = new SqlServerDocumentTextProcessingExecutor(connections, primary, audit, processing, discovery);
var protection = new SqlServerBackupProtectionService(connections, primary, audit, settings);
var processingHealth = await processing.GetHealthAsync();
var protectionHealth = await protection.GetHealthAsync();
var discoveryHealth = await discovery.GetHealthAsync();
var visualHealth = await visual.GetHealthAsync();

if (!backupOnly && !processingHealth.IsReady)
{
    Console.Error.WriteLine(JsonSerializer.Serialize(new { service = "MAM.Worker", phase = "P12", status = "Degraded", correlationId = Guid.NewGuid().ToString("N"), processing = processingHealth }));
    Environment.ExitCode = 3;
    return;
}

if (!backupOnly && !discoveryHealth.IsReady)
{
    Console.Error.WriteLine(JsonSerializer.Serialize(new { service = "MAM.Worker", phase = "P12", status = "Degraded", correlationId = Guid.NewGuid().ToString("N"), discovery = discoveryHealth }));
    Environment.ExitCode = 6;
    return;
}

if (!processingOnly && !protectionHealth.IsReady)
{
    Console.Error.WriteLine(JsonSerializer.Serialize(new { service = "MAM.Worker", phase = "P12", status = "Degraded", correlationId = Guid.NewGuid().ToString("N"), protection = protectionHealth, action = "backup-jobs-remain-fail-closed-and-retryable" }));
}

Console.WriteLine(JsonSerializer.Serialize(new { service = "MAM.Worker", phase = "P12", status = protectionHealth.IsReady ? "Ready" : "Degraded", correlationId = Guid.NewGuid().ToString("N"), workerId, build, primary = primary.TargetId, backup = protectionHealth.BackupTargetId, discovery = discoveryHealth.Provider, visual = new { visualHealth.IsReady, visualHealth.Provider, visualHealth.ModelId, visualHealth.ModelVersion, visualHealth.Dimensions }, processOutputEncoding = Console.OutputEncoding.WebName }));

// Keep the worker alive when a transient SQL error prevents leasing the next job.
// A lease cannot be assumed acquired until LeaseNextAsync has committed successfully.
var consecutiveLeaseFailures = 0;
var nextBackupDiscoveryUtc = DateTimeOffset.MinValue;
do
{
    try
    {
    var didWork = false;

    if (!backupOnly)
    {
        var job = await processing.LeaseNextAsync(workerId);
        if (job is not null)
        {
            didWork = true;
            if (legacyCrashAfterProcessingLease)
            {
                var correlationId = $"processing-{job.JobId:N}";
                Console.Error.WriteLine(JsonSerializer.Serialize(new { eventName = "intentional-crash-after-lease", correlationId, job.JobId, workerId }));
                Environment.ExitCode = 86;
                return;
            }

            // One asset per polling cycle; only mutually independent profiles of that
            // asset can share a batch. VisualSegments and VisualIndex always use the
            // existing dependency-driven sequential execution path.
            var batch = await SameAssetProcessingBatch.RunAsync(
                job,
                once ? 1 : settings.Jobs.MaxConcurrentIndependentProfilesPerAsset,
                (assetId, excludedProfiles) => processing.LeaseNextIndependentForAssetAsync(assetId, workerId, excludedProfiles),
                ProcessLeasedJobAsync);
            if (batch.JobCount > 1)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    eventName = "same-asset-parallel-batch-finished",
                    assetId = batch.AssetId, jobs = batch.JobCount, failed = batch.FailedJobCount,
                    workerId
                }));
            }
            if (once && batch.FailedJobCount > 0) { Environment.ExitCode = 4; return; }
            if (batch.LeaseError is not null) ExceptionDispatchInfo.Capture(batch.LeaseError).Throw();
            if (once) break;
        }
    }

    if (!processingOnly)
    {
        // Discovery scans the catalog; leasing existing backup jobs must not
        // repeat that scan for every processing cycle.
        if (once || DateTimeOffset.UtcNow >= nextBackupDiscoveryUtc)
        {
            var queued = await protection.QueueEligibleOriginalsAsync();
            nextBackupDiscoveryUtc = DateTimeOffset.UtcNow.AddSeconds(15);
            if (queued > 0) Console.WriteLine(JsonSerializer.Serialize(new { eventName = "backup-queued", correlationId = Guid.NewGuid().ToString("N"), count = queued, workerId }));
        }

        var backup = await protection.LeaseNextAsync(workerId);
        if (backup is not null)
        {
            didWork = true;
            var correlationId = $"backup-{backup.JobId:N}";
            Console.WriteLine(JsonSerializer.Serialize(new { eventName = "backup-leased", correlationId, backup.JobId, backup.AssetId, backup.AttemptCount, workerId }));
            if (crashAfterBackupLease)
            {
                Console.Error.WriteLine(JsonSerializer.Serialize(new { eventName = "intentional-crash-after-lease", correlationId, backup.JobId, workerId }));
                Environment.ExitCode = 86;
                return;
            }

            try
            {
                using var backupExecution = new CancellationTokenSource();
                using var backupTimer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Min(Math.Max(1, settings.Jobs.HeartbeatSeconds), Math.Max(1, Math.Max(15, settings.Jobs.LeaseSeconds) / 3))));
                var backupHeartbeat = Task.Run(async () =>
                {
                    try
                    {
                        while (await backupTimer.WaitForNextTickAsync(backupExecution.Token))
                            await protection.RenewLeaseAsync(backup, workerId, backupExecution.Token);
                    }
                    catch (OperationCanceledException) when (backupExecution.IsCancellationRequested) { }
                    catch
                    {
                        backupExecution.Cancel();
                        throw;
                    }
                });
                MAM.Application.Protection.BackupProtectionRecord result;
                try
                {
                    result = await protection.ExecuteAsync(backup, workerId, backupExecution.Token);
                }
                finally
                {
                    backupExecution.Cancel();
                    await backupHeartbeat;
                }
                Console.WriteLine(JsonSerializer.Serialize(new { eventName = "backup-finished", correlationId, backup.JobId, backup.AssetId, result.State, result.VerifiedAtUtc, workerId }));
                if (once && result.State != MAM.Application.Protection.BackupProtectionState.Protected)
                {
                    Environment.ExitCode = 5;
                    return;
                }
            }
            catch (Exception ex)
            {
                runtimeInspector.Write(new RuntimeDiagnosticEvent(
                    "Error",
                    "backup-job-failed",
                    ex.Message,
                    ex.GetType().FullName,
                    ex.ToString(),
                    correlationId,
                    Metadata: new Dictionary<string, string?>
                    {
                        ["jobId"] = backup.JobId.ToString("D"),
                        ["assetId"] = backup.AssetId.ToString("D"),
                        ["workerId"] = workerId
                    }));
                var detail = Short(ex.Message, 800);
                Console.Error.WriteLine(JsonSerializer.Serialize(new { eventName = "backup-failed", correlationId, backup.JobId, backup.AssetId, error = ex.GetType().Name, detail, workerId }));
                if (once) { Environment.ExitCode = 5; return; }
            }
        }
    }

    if (once) break;
    if (!didWork) await Task.Delay(1000);
    consecutiveLeaseFailures = 0;
    }
    catch (Exception ex) when (ex is SqlException or TimeoutException ||
                               ex is InvalidOperationException { InnerException: SqlException or TimeoutException })
    {
        var sqlErrorNumber = (ex as SqlException ?? ex.InnerException as SqlException)?.Number;
        // SQL timeout/deadlock/connection loss must not terminate the entire worker.
        // Never change a job's state here: the database lease is authoritative.
        consecutiveLeaseFailures = Math.Min(30, consecutiveLeaseFailures + 1);
        var backoffSeconds = Math.Min(60, 1 << Math.Min(consecutiveLeaseFailures, 6));
        var correlationId = Guid.NewGuid().ToString("N");
        runtimeInspector.Write(new RuntimeDiagnosticEvent(
            "Error", "worker-sql-cycle-failed", ex.Message, ex.GetType().FullName,
            ex.ToString(), correlationId,
            Metadata: new Dictionary<string, string?>
            {
                ["sqlErrorNumber"] = sqlErrorNumber?.ToString(),
                ["consecutiveFailures"] = consecutiveLeaseFailures.ToString(),
                ["backoffSeconds"] = backoffSeconds.ToString(),
                ["workerId"] = workerId
            }));
        Console.Error.WriteLine(JsonSerializer.Serialize(new
        {
            eventName = "worker-sql-cycle-failed", correlationId, workerId,
            error = ex.GetType().Name, sqlErrorNumber, backoffSeconds
        }));
        if (once) { Environment.ExitCode = 7; return; }
        await Task.Delay(TimeSpan.FromSeconds(backoffSeconds));
    }
}
while (true);

// Each profile retains its own SQL lease, heartbeat, failure record and completion
// status. A failure here never cancels a sibling profile of the same asset.
async Task<bool> ProcessLeasedJobAsync(ProcessingJobSnapshot job)
{
    var correlationId = $"processing-{job.JobId:N}";
    Console.WriteLine(JsonSerializer.Serialize(new { eventName = "leased", correlationId, job.JobId, job.AssetId, job.ProfileId, job.AttemptCount, workerId }));
    try
    {
        var documentProfile = string.Equals(job.ProfileId, BuiltInProcessingProfiles.Inspect, StringComparison.OrdinalIgnoreCase)
                              || string.Equals(job.ProfileId, BuiltInProcessingProfiles.PdfInline, StringComparison.OrdinalIgnoreCase)
                              || string.Equals(job.ProfileId, BuiltInProcessingProfiles.OcrText, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(job.ProfileId, BuiltInProcessingProfiles.VisualSegments, StringComparison.OrdinalIgnoreCase)
            || string.Equals(job.ProfileId, BuiltInProcessingProfiles.VisualIndex, StringComparison.OrdinalIgnoreCase))
        {
            await RunWithLeaseHeartbeatAsync(job, workerId, settings.Jobs, processing,
                token => visualProcessing.ProcessAsync(job, workerId, token));
        }
        else if (documentProfile && await document.CanHandleAsync(job.AssetId))
        {
            await RunWithLeaseHeartbeatAsync(job, workerId, settings.Jobs, processing,
                token => document.ProcessAsync(job, workerId, token));
        }
        else if (string.Equals(job.ProfileId, BuiltInProcessingProfiles.OcrText, StringComparison.OrdinalIgnoreCase))
        {
            await discovery.SetExtractionStatusAsync(job.AssetId, DiscoverySources.Ocr, "Running", 10, "Running Arabic/English OCR.", false);
            await RunWithLeaseHeartbeatAsync(job, workerId, settings.Jobs, processing,
                token => ocr.ProcessAsync(job, workerId, token));
            await discovery.SetExtractionStatusAsync(job.AssetId, DiscoverySources.Ocr, "Running", 90, "Indexing OCR text and page boundaries.", false);
            await IndexOcrDerivativeAsync(job.AssetId, processing, discovery);
            await discovery.SetExtractionStatusAsync(job.AssetId, DiscoverySources.Ocr, "Succeeded", 100, "OCR text is indexed and searchable.", true);
        }
        else if (string.Equals(job.ProfileId, BuiltInProcessingProfiles.TranscriptText, StringComparison.OrdinalIgnoreCase))
        {
            await RunWithLeaseHeartbeatAsync(job, workerId, settings.Jobs, processing,
                token => transcript.ProcessAsync(job, workerId, token));
            await QueueOrRetryAsync(job.AssetId, BuiltInProcessingProfiles.VisualSegments, processing, workerId);
        }
        else
        {
            await RunWithLeaseHeartbeatAsync(job, workerId, settings.Jobs, processing,
                token => processing.ProcessAsync(job, workerId, token));
            if (string.Equals(job.ProfileId, BuiltInProcessingProfiles.Inspect, StringComparison.OrdinalIgnoreCase))
                await IndexDetectedMetadataAsync(job.AssetId, processing, discovery);
            if (string.Equals(job.ProfileId, BuiltInProcessingProfiles.ImagePreview, StringComparison.OrdinalIgnoreCase))
                {
                try
                {
                    await QueueOrRetryAsync(job.AssetId, BuiltInProcessingProfiles.VisualIndex, processing, workerId);
                }
                catch (ProcessingRequestException ex) when (ex.StatusCode == 415 && ex.Code == "visual_index_media_type_not_supported")
                {
                    // A legacy preview job may refer to a non-image original.
                    // The preview already completed; preserve its result and do not
                    // bypass the authoritative original-media compatibility check.
                    runtimeInspector.Write(new RuntimeDiagnosticEvent(
                        "Information", "visual-index-followup-skipped",
                        "Original media is not eligible for asset-level visual indexing.",
                        CorrelationId: correlationId,
                        Metadata: new Dictionary<string, string?>
                        {
                            ["assetId"] = job.AssetId.ToString("D"),
                            ["jobId"] = job.JobId.ToString("D"),
                            ["reason"] = ex.Code
                        }));
                }
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new { eventName = "completed", correlationId, job.JobId, job.AssetId, job.ProfileId, workerId }));
        return true;
    }
    catch (Exception ex)
    {
        runtimeInspector.Write(new RuntimeDiagnosticEvent(
            "Error",
            "processing-job-failed",
            ex.Message,
            ex.GetType().FullName,
            ex.ToString(),
            correlationId,
            Metadata: new Dictionary<string, string?>
            {
                ["jobId"] = job.JobId.ToString("D"),
                ["assetId"] = job.AssetId.ToString("D"),
                ["profileId"] = job.ProfileId,
                ["workerId"] = workerId
            }));
        if (string.Equals(job.ProfileId, BuiltInProcessingProfiles.OcrText, StringComparison.OrdinalIgnoreCase))
        {
            try { await discovery.SetExtractionStatusAsync(job.AssetId, DiscoverySources.Ocr, "Failed", 0, Short(ex.Message, 280), false); } catch { }
        }
        var detail = Short(ex.Message, 800);
        Console.Error.WriteLine(JsonSerializer.Serialize(new { eventName = "failed", correlationId, job.JobId, job.AssetId, job.ProfileId, error = ex.GetType().Name, detail, workerId }));
        return false;
    }
}

static async Task RunWithLeaseHeartbeatAsync(
    ProcessingJobSnapshot job,
    string workerId,
    JobsSettings jobs,
    IMediaProcessingService processing,
    Func<CancellationToken, Task> execute,
    CancellationToken cancellationToken = default)
{
    var leaseSeconds = Math.Max(3, jobs.LeaseSeconds);
    var heartbeatSeconds = Math.Min(Math.Max(1, jobs.HeartbeatSeconds), Math.Max(1, leaseSeconds / 3));
    using var execution = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    var heartbeatFailure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    var completed = 0;

    var heartbeatTask = Task.Run(async () =>
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(heartbeatSeconds));
            while (await timer.WaitForNextTickAsync(execution.Token))
            {
                if (Volatile.Read(ref completed) != 0) break;
                try
                {
                    await processing.HeartbeatAsync(job.JobId, workerId, execution.Token);
                }
                catch (Exception) when (Volatile.Read(ref completed) != 0)
                {
                    break;
                }
                catch (Exception ex)
                {
                    heartbeatFailure.TrySetResult(ex);
                    execution.Cancel();
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (execution.IsCancellationRequested)
        {
        }
    }, CancellationToken.None);

    Task workTask;
    try
    {
        workTask = execute(execution.Token);
    }
    catch
    {
        Interlocked.Exchange(ref completed, 1);
        execution.Cancel();
        try { await heartbeatTask; } catch (OperationCanceledException) { }
        throw;
    }

    try
    {
        var first = await Task.WhenAny(workTask, heartbeatFailure.Task);
        if (first == heartbeatFailure.Task)
        {
            var heartbeatException = await heartbeatFailure.Task;
            execution.Cancel();
            try { await workTask; } catch (OperationCanceledException) when (execution.IsCancellationRequested) { }
            throw new InvalidOperationException(
                $"Processing lease heartbeat failed for job {job.JobId:D}; active work was cancelled to prevent duplicate execution.",
                heartbeatException);
        }

        await workTask;
    }
    finally
    {
        Interlocked.Exchange(ref completed, 1);
        execution.Cancel();
        try { await heartbeatTask; } catch (OperationCanceledException) { }
    }
}

static async Task QueueOrRetryAsync(Guid assetId, string profileId, IMediaProcessingService processing, string actor)
{
    var queued = await processing.EnqueueAsync(assetId, profileId, actor);
    if (queued.State == ProcessingJobState.Failed)
        await processing.RetryAsync(queued.JobId, actor);
}

static async Task IndexOcrDerivativeAsync(Guid assetId, IMediaProcessingService processing, IDiscoveryService discovery)
{
    var derivative = (await processing.ListDerivativesAsync(assetId))
        .Where(item => string.Equals(item.ProfileId, BuiltInProcessingProfiles.OcrText, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(item => item.CreatedAtUtc)
        .FirstOrDefault() ?? throw new InvalidDataException("OCR derivative is missing after successful OCR processing.");

    var payload = await processing.OpenDerivativeAsync(assetId, derivative.DerivativeId)
        ?? throw new InvalidDataException("OCR derivative cannot be opened for indexing.");
    using var reader = new StreamReader(payload.Content, detectEncodingFromByteOrderMarks: true);
    var text = await reader.ReadToEndAsync();
    var segments = ParseOcrSegments(text);
    await discovery.UpsertTextAsync(assetId, DiscoverySources.Ocr, "ara+eng", text, derivative.Sha256, segments);
}

static async Task IndexDetectedMetadataAsync(Guid assetId, IMediaProcessingService processing, IDiscoveryService discovery)
{
    var technical = await processing.GetTechnicalMetadataAsync(assetId);
    if (technical is null) return;

    var parts = new List<string>
    {
        $"mediaType {technical.MediaType}",
        technical.DurationSeconds is null ? string.Empty : $"duration {technical.DurationSeconds:0.###}",
        technical.Width is null || technical.Height is null ? string.Empty : $"dimensions {technical.Width}x{technical.Height}",
        string.IsNullOrWhiteSpace(technical.VideoCodec) ? string.Empty : $"videoCodec {technical.VideoCodec}",
        string.IsNullOrWhiteSpace(technical.AudioCodec) ? string.Empty : $"audioCodec {technical.AudioCodec}"
    };

    try
    {
        using var json = JsonDocument.Parse(technical.RawJson);
        if (json.RootElement.TryGetProperty("format", out var format) && format.TryGetProperty("tags", out var formatTags) && formatTags.ValueKind == JsonValueKind.Object)
            AddMetadataTags(formatTags, parts);
        if (json.RootElement.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
                if (stream.TryGetProperty("tags", out var streamTags) && streamTags.ValueKind == JsonValueKind.Object)
                    AddMetadataTags(streamTags, parts);
        }
    }
    catch (JsonException)
    {
        // The authoritative technical snapshot remains available even if a vendor emitted malformed optional tags.
    }

    var text = string.Join(' ', parts.Where(part => !string.IsNullOrWhiteSpace(part))).Trim();
    if (text.Length > 0)
        await discovery.UpsertTextAsync(assetId, DiscoverySources.Metadata, null, text, null, null);
}

static void AddMetadataTags(JsonElement tags, ICollection<string> output)
{
    foreach (var property in tags.EnumerateObject().Take(100))
    {
        var value = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.ToString();
        if (string.IsNullOrWhiteSpace(value)) continue;
        value = value.Trim();
        if (value.Length > 1000) value = value[..1000];
        output.Add($"{property.Name} {value}");
    }
}

static IReadOnlyList<TextSegmentSnapshot> ParseOcrSegments(string text)
{
    var result = new List<TextSegmentSnapshot>();
    var normalized = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    var matches = Regex.Matches(normalized, @"(?m)^--- Page (?<page>\d+) ---\s*$", RegexOptions.CultureInvariant);
    if (matches.Count == 0)
    {
        if (!string.IsNullOrWhiteSpace(normalized)) result.Add(new TextSegmentSnapshot(0, null, null, 1, normalized.Trim()));
        return result;
    }
    for (var i = 0; i < matches.Count; i++)
    {
        var page = int.Parse(matches[i].Groups["page"].Value, System.Globalization.CultureInfo.InvariantCulture);
        var start = matches[i].Index + matches[i].Length;
        var end = i + 1 < matches.Count ? matches[i + 1].Index : normalized.Length;
        var pageText = normalized[start..end].Trim();
        if (pageText.Length > 0) result.Add(new TextSegmentSnapshot(result.Count, null, null, page, pageText));
    }
    return result;
}

static string Short(string value, int max) => string.IsNullOrEmpty(value) ? string.Empty : value[..Math.Min(value.Length, max)];