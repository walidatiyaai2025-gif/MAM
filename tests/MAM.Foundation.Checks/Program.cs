using MAM.Application.Diagnostics;
using MAM.Application.Identity;
using MAM.Infrastructure.Configuration;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: MAM.Foundation.Checks <development-config> <production-template>");
    return 2;
}

var failures = new List<string>();
void Check(bool condition, string message)
{
    if (!condition) failures.Add(message);
}

var downLevelAliases = ActiveDirectoryIdentity.ResolveAliases(@"DA\setup", "DA", "da.gov.kw");
Check(downLevelAliases.Contains(@"DA\setup", StringComparer.OrdinalIgnoreCase), "AD down-level identity must remain an alias.");
Check(downLevelAliases.Contains("setup@da.gov.kw", StringComparer.OrdinalIgnoreCase), "AD down-level identity must resolve to the trusted UPN alias.");
Check(downLevelAliases.Contains("setup", StringComparer.OrdinalIgnoreCase), "AD down-level identity must resolve to the trusted account alias.");

var upnAliases = ActiveDirectoryIdentity.ResolveAliases("setup@da.gov.kw", "DA", "da.gov.kw");
Check(upnAliases.Contains(@"DA\setup", StringComparer.OrdinalIgnoreCase), "Non-domain form login UPN must resolve to the same down-level MAM identity.");
Check(upnAliases.Contains("setup", StringComparer.OrdinalIgnoreCase), "Non-domain form login UPN must resolve to the same account alias.");

var bareAliases = ActiveDirectoryIdentity.ResolveAliases("setup", "DA", "da.gov.kw");
Check(bareAliases.Contains(@"DA\setup", StringComparer.OrdinalIgnoreCase), "Bare trusted account must resolve to down-level form.");
Check(bareAliases.Contains("setup@da.gov.kw", StringComparer.OrdinalIgnoreCase), "Bare trusted account must resolve to UPN form.");

var foreignDownLevel = ActiveDirectoryIdentity.ResolveAliases(@"OTHER\setup", "DA", "da.gov.kw");
Check(foreignDownLevel.Count == 1 && foreignDownLevel.Contains(@"OTHER\setup", StringComparer.OrdinalIgnoreCase), "Foreign down-level domains must not gain trusted DA aliases.");

var foreignUpn = ActiveDirectoryIdentity.ResolveAliases("setup@other.example", "DA", "da.gov.kw");
Check(foreignUpn.Count == 1 && foreignUpn.Contains("setup@other.example", StringComparer.OrdinalIgnoreCase), "Foreign UPN domains must not gain trusted DA aliases.");

var buildInfo = BuildInfo.Current;
Check(!string.IsNullOrWhiteSpace(buildInfo.Version), "Build version must be surfaced.");
Check(!string.IsNullOrWhiteSpace(buildInfo.CommitSha), "Build commit SHA field must be surfaced.");
Check(!string.IsNullOrWhiteSpace(buildInfo.BuildNumber), "Build number field must be surfaced.");
Check(!string.IsNullOrWhiteSpace(buildInfo.BuildTimestampUtc), "Build timestamp field must be surfaced.");
Check(!string.IsNullOrWhiteSpace(buildInfo.EnvironmentName), "Environment name must be surfaced.");
if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
{
    Check(buildInfo.CommitSha != "local", "CI build must stamp the commit SHA into assembly metadata.");
    Check(buildInfo.BuildNumber != "local", "CI build must stamp the build number into assembly metadata.");
    Check(buildInfo.BuildTimestampUtc != "not-stamped", "CI build must stamp the UTC build timestamp into assembly metadata.");
}

try
{
    var webProject = File.ReadAllText("src/MAM.Web/MAM.Web.csproj");
    var desktopProject = File.ReadAllText("src/MAM.Desktop/MAM.Desktop.csproj");
    var webProgram = File.ReadAllText("src/MAM.Web/Program.cs");
    var desktopXaml = File.ReadAllText("src/MAM.Desktop/MainWindow.xaml");

    Check(!webProject.Contains("MAM.Infrastructure", StringComparison.Ordinal), "Web client must not reference the server-side Infrastructure project.");
    Check(!desktopProject.Contains("MAM.Infrastructure", StringComparison.Ordinal), "Desktop client must not reference the server-side Infrastructure project.");
    Check(!webProgram.Contains("MamSettingsLoader", StringComparison.Ordinal), "Web client must not load server database/storage configuration.");
    Check(desktopXaml.Contains("BuildIdentityText", StringComparison.Ordinal), "Desktop deployable must surface stamped build identity.");
}
catch (Exception ex)
{
    failures.Add($"Client/server architecture checks could not run: {ex.Message}");
}

try
{
    var workerProgram = File.ReadAllText("src/MAM.Worker/Program.cs");
    var processingTool = File.ReadAllText("src/MAM.Infrastructure/Processing/ProcessingExternalTool.cs");
    var processingPage = File.ReadAllText("src/MAM.Api/P127ProcessingEndpoints.cs");

    var assetBatchSource = File.ReadAllText("src/MAM.Worker/SameAssetProcessingBatch.cs");
    var mediaServiceSource = File.ReadAllText("src/MAM.Infrastructure/Processing/SqlServerMediaProcessingService.cs");
    var documentServiceSource = File.ReadAllText("src/MAM.Infrastructure/Processing/SqlServerDocumentTextProcessingExecutor.cs");
    var discoveryServiceSource = File.ReadAllText("src/MAM.Infrastructure/Discovery/SqlServerDiscoveryService.cs");
    Check(workerProgram.Contains("SameAssetProcessingBatch.RunAsync", StringComparison.Ordinal) &&
          workerProgram.Contains("MaxConcurrentIndependentProfilesPerAsset", StringComparison.Ordinal),
        "Worker must execute bounded same-asset profile batches rather than unrelated assets.");
    Check(assetBatchSource.Contains("first.AssetId", StringComparison.Ordinal) &&
          assetBatchSource.Contains("Task.WhenAll(tasks)", StringComparison.Ordinal) &&
          assetBatchSource.Contains("CanRunInParallel", StringComparison.Ordinal),
        "Parallel batching must be constrained by asset identity, independence and all-job completion.");
    Check(!assetBatchSource.Contains("BuiltInProcessingProfiles.VisualSegments,", StringComparison.Ordinal) &&
          !assetBatchSource.Contains("BuiltInProcessingProfiles.VisualIndex,", StringComparison.Ordinal),
        "Dependent visual profiles must not be added to the independent batch allowlist.");
    Check(mediaServiceSource.Contains("LeaseNextIndependentForAssetAsync", StringComparison.Ordinal) &&
          mediaServiceSource.Contains("j.AssetId=@AssetId", StringComparison.Ordinal) &&
          mediaServiceSource.Contains("UPDLOCK,READPAST,ROWLOCK", StringComparison.Ordinal),
        "Same-asset sibling leasing must be scoped and SQL-locked.");
    Check(mediaServiceSource.Contains("MamTechnicalMetadata WITH (UPDLOCK,HOLDLOCK)", StringComparison.Ordinal) &&
          documentServiceSource.Contains("MamTechnicalMetadata WITH (UPDLOCK,HOLDLOCK)", StringComparison.Ordinal) &&
          discoveryServiceSource.Contains("MamAssetSearchContent WITH (HOLDLOCK)", StringComparison.Ordinal),
        "Concurrent profile results must not race on first technical/discovery metadata insert.");
    Check(workerProgram.Contains("RunWithLeaseHeartbeatAsync", StringComparison.Ordinal),
        "Worker must keep every leased processing job alive during long-running stages.");
    Check(workerProgram.Contains("ex is SqlException or TimeoutException", StringComparison.Ordinal) &&
          workerProgram.Contains("InvalidOperationException { InnerException: SqlException or TimeoutException }", StringComparison.Ordinal) &&
          workerProgram.Contains("worker-sql-cycle-failed", StringComparison.Ordinal) &&
          workerProgram.Contains("consecutiveLeaseFailures", StringComparison.Ordinal) &&
          workerProgram.Contains("await Task.Delay(TimeSpan.FromSeconds(backoffSeconds))", StringComparison.Ordinal),
        "Worker must survive a SQL timeout during lease acquisition with bounded retry and diagnostics.");
    Check(workerProgram.Contains("if (once) { Environment.ExitCode = 7; return; }", StringComparison.Ordinal),
        "One-shot Worker must report failure when SQL lease acquisition fails.");
    Check(workerProgram.Contains("PeriodicTimer", StringComparison.Ordinal),
        "Worker lease keepalive must renew periodically instead of only between processing stages.");
    Check(workerProgram.Contains("processing.HeartbeatAsync(job.JobId, workerId", StringComparison.Ordinal),
        "Worker lease keepalive must renew the authoritative SQL processing lease.");
    Check(processingTool.Contains("process.Kill(entireProcessTree: true)", StringComparison.Ordinal),
        "Cancelling a processing lease must terminate the active external tool process tree.");
    Check(processingPage.Contains("ex.Number == 3980", StringComparison.Ordinal),
        "Processing queue paging must recover once from SQL Server aborted-batch error 3980.");
    Check(processingPage.Contains("countConnection", StringComparison.Ordinal) &&
          processingPage.Contains("pageConnection", StringComparison.Ordinal),
        "Processing queue count and page reads must use independent SQL connections.");
}
catch (Exception ex)
{
    failures.Add($"Production processing resilience checks could not run: {ex.Message}");
}

try
{
    var development = MamSettingsLoader.Load(args[0]);
    Check(development.Environment.SupportedCultures.Contains("ar-KW"), "Development config must include Arabic culture.");
    Check(development.Environment.SupportedCultures.Contains("en-US"), "Development config must include English culture.");
    Check(development.Storage.Primary.Id != development.Storage.Backup.Id, "Primary and Backup IDs must differ.");
    Check(development.Storage.Backup.VerifyChecksum, "Backup checksum verification must be enabled.");
    Check(development.Upload.ChecksumAlgorithm == "SHA256", "Upload checksum algorithm must be SHA256.");
    Check(development.Server.Health.EndpointEnabled, "Health endpoint must be enabled.");
    Check(development.Jobs.StaleJobRecoveryEnabled, "Stale job recovery must be enabled.");
    Check(development.Jobs.MaxConcurrentIndependentProfilesPerAsset is >= 1 and <= 4,
        "Same-asset processing limit must be a bounded configured value.");
    Check(development.Search.FacetsEnabled, "Search facets must be enabled.");
    Check(development.Retention.PurgePrimaryAndBackupTogether, "Deletion workflow must preserve Primary/Backup consistency.");
    Check(!development.Logging.IncludeSensitiveMetadata, "Sensitive metadata logging must remain disabled.");
    Check(development.Brand.PreserveLogoOriginalColors, "Diwan crest colors must be preserved.");
}
catch (Exception ex)
{
    failures.Add($"Development config should be valid: {ex.Message}");
}

try
{
    _ = MamSettingsLoader.Load(args[1]);
    failures.Add("Production template must fail validation until deployment placeholders are replaced.");
}
catch (MamConfigurationException ex)
{
    Check(ex.Errors.Count >= 5, "Production template failure must include multiple explicit deployment errors.");
}

Check(MamSettingsValidator.Validate(new MamSettings()).Count >= 20, "Missing critical settings must fail closed with comprehensive explicit errors.");

try
{
    var sameTarget = MamSettingsLoader.Load(args[0]);
    sameTarget.Storage.Backup.Id = sameTarget.Storage.Primary.Id;
    Check(MamSettingsValidator.Validate(sameTarget).Any(static e => e.Contains("must be different", StringComparison.OrdinalIgnoreCase)), "Same Primary/Backup identity must be rejected.");

    var hiddenEnvironment = MamSettingsLoader.Load(args[0]);
    hiddenEnvironment.Brand.ShowEnvironmentBadge = false;
    Check(MamSettingsValidator.Validate(hiddenEnvironment).Any(static e => e.Contains("ShowEnvironmentBadge", StringComparison.OrdinalIgnoreCase)), "Non-production environment badge must be mandatory.");

    var unsupportedEnvironment = MamSettingsLoader.Load(args[0]);
    unsupportedEnvironment.Environment.Name = "Mystery";
    Check(MamSettingsValidator.Validate(unsupportedEnvironment).Any(static e => e.Contains("Environment.Name", StringComparison.OrdinalIgnoreCase)), "Unsupported environment names must be rejected.");

    var unsupportedAuth = MamSettingsLoader.Load(args[0]);
    unsupportedAuth.Auth.Mode = "CustomUnsafe";
    Check(MamSettingsValidator.Validate(unsupportedAuth).Any(static e => e.Contains("Auth.Mode", StringComparison.OrdinalIgnoreCase)), "Unsupported authentication modes must be rejected.");

    var implicitMigration = MamSettingsLoader.Load(args[0]);
    implicitMigration.Database.MigrationMode = "Automatic";
    Check(MamSettingsValidator.Validate(implicitMigration).Any(static e => e.Contains("MigrationMode", StringComparison.OrdinalIgnoreCase)), "Automatic/implicit migration mode must be rejected.");

    var incompletePrimary = MamSettingsLoader.Load(args[0]);
    incompletePrimary.Storage.Primary.OriginalsPrefix = string.Empty;
    Check(MamSettingsValidator.Validate(incompletePrimary).Any(static e => e.Contains("OriginalsPrefix", StringComparison.OrdinalIgnoreCase)), "Missing Primary originals prefix must be rejected.");

    var traversalPrimary = MamSettingsLoader.Load(args[0]);
    traversalPrimary.Storage.Primary.OriginalsPrefix = "../outside";
    Check(MamSettingsValidator.Validate(traversalPrimary).Any(static e => e.Contains("managed relative path", StringComparison.OrdinalIgnoreCase)), "Storage managed paths must reject traversal.");

    var unsafeExtension = MamSettingsLoader.Load(args[0]);
    unsafeExtension.Upload.AllowedExtensions = ["../../exe"];
    Check(MamSettingsValidator.Validate(unsafeExtension).Any(static e => e.Contains("AllowedExtensions", StringComparison.OrdinalIgnoreCase)), "Upload extension policy must reject path-like values.");

    var unsafeApiPath = MamSettingsLoader.Load(args[0]);
    unsafeApiPath.Server.ApiBasePath = "api?override=true";
    Check(MamSettingsValidator.Validate(unsafeApiPath).Any(static e => e.Contains("ApiBasePath", StringComparison.OrdinalIgnoreCase)), "API base path must be an absolute application path without query/fragment components.");

    var insecureProductionOrigin = MamSettingsLoader.Load(args[0]);
    insecureProductionOrigin.Environment.Name = "Production";
    insecureProductionOrigin.Brand.ShowEnvironmentBadge = false;
    insecureProductionOrigin.Server.PublicBaseUrl = "https://mam.example.invalid";
    insecureProductionOrigin.Server.AllowedOrigins = ["http://mam.example.invalid"];
    Check(MamSettingsValidator.Validate(insecureProductionOrigin).Any(static e => e.Contains("AllowedOrigins", StringComparison.OrdinalIgnoreCase)), "Production origins must be explicit HTTPS origins.");

    var unprotectedBackup = MamSettingsLoader.Load(args[0]);
    unprotectedBackup.Storage.Backup.VerifyChecksum = false;
    Check(MamSettingsValidator.Validate(unprotectedBackup).Any(static e => e.Contains("VerifyChecksum", StringComparison.OrdinalIgnoreCase)), "Backup without checksum verification must be rejected.");

    var unsafeLogging = MamSettingsLoader.Load(args[0]);
    unsafeLogging.Logging.IncludeSensitiveMetadata = true;
    Check(MamSettingsValidator.Validate(unsafeLogging).Any(static e => e.Contains("IncludeSensitiveMetadata", StringComparison.OrdinalIgnoreCase)), "Sensitive metadata logging must be rejected.");

    var brokenJobs = MamSettingsLoader.Load(args[0]);
    brokenJobs.Jobs.HeartbeatSeconds = brokenJobs.Jobs.LeaseSeconds;
    Check(MamSettingsValidator.Validate(brokenJobs).Any(static e => e.Contains("HeartbeatSeconds", StringComparison.OrdinalIgnoreCase)), "Job heartbeat must be shorter than the durable lease.");
}
catch (Exception ex)
{
    failures.Add($"Mutation checks could not run: {ex.Message}");
}

var tempConfig = Path.GetTempFileName();
try
{
    var json = File.ReadAllText(args[0]);
    json = json.Replace("\"Environment\": {", "\"UndocumentedDangerousSwitch\": true,\n  \"Environment\": {", StringComparison.Ordinal);
    File.WriteAllText(tempConfig, json);

    try
    {
        _ = MamSettingsLoader.Load(tempConfig);
        failures.Add("Undocumented configuration keys must be rejected instead of silently ignored.");
    }
    catch (MamConfigurationException ex)
    {
        Check(ex.Errors.Any(static e => e.Contains("schema", StringComparison.OrdinalIgnoreCase)), "Unknown-key failure must be reported as a configuration schema error.");
    }
}
finally
{
    File.Delete(tempConfig);
}

var nullConfig = Path.GetTempFileName();
try
{
    var json = File.ReadAllText(args[0])
        .Replace("\"Storage\": {", "\"Storage\": null,\n  \"IgnoredStorageReplacement\": {", StringComparison.Ordinal);
    var start = json.IndexOf("  \"IgnoredStorageReplacement\": {", StringComparison.Ordinal);
    if (start >= 0)
    {
        var uploadStart = json.IndexOf("  \"Upload\": {", start, StringComparison.Ordinal);
        if (uploadStart >= 0)
        {
            json = json[..start] + json[uploadStart..];
        }
    }
    File.WriteAllText(nullConfig, json);

    try
    {
        _ = MamSettingsLoader.Load(nullConfig);
        failures.Add("Null critical configuration sections must fail validation.");
    }
    catch (MamConfigurationException ex)
    {
        Check(ex.Errors.Any(static e => e.Contains("Storage.Primary", StringComparison.OrdinalIgnoreCase)), "Null Storage must produce explicit storage validation errors rather than a runtime null-reference failure.");
    }
}
finally
{
    File.Delete(nullConfig);
}

if (failures.Count > 0)
{
    foreach (var failure in failures) Console.Error.WriteLine($"FAIL: {failure}");
    return 1;
}

Console.WriteLine("PASS: P00 foundation configuration, build metadata, client/server boundaries, security and centralized architecture invariants.");
return 0;
