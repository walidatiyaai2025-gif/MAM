using System.Security.Claims;
using MAM.Api.Security;
using MAM.Application.Administration;
using MAM.Application.Auditing;
using MAM.Application.BulkImport;
using MAM.Application.Catalog;
using MAM.Application.Curation;
using MAM.Application.Diagnostics;
using MAM.Application.Discovery;
using MAM.Application.Identity;
using MAM.Application.Metadata;
using MAM.Application.Operations;
using MAM.Application.Processing;
using MAM.Application.Protection;
using MAM.Application.Storage;
using MAM.Application.Uploads;
using MAM.Domain.Assets;
using MAM.Infrastructure.Auditing;
using MAM.Infrastructure.BulkImport;
using MAM.Infrastructure.Catalog;
using MAM.Infrastructure.Configuration;
using MAM.Infrastructure.Curation;
using MAM.Infrastructure.Demo;
using MAM.Infrastructure.Processing;
using MAM.Infrastructure.Protection;
using MAM.Infrastructure.Secrets;
using MAM.Infrastructure.Storage;
using MAM.Infrastructure.Uploads;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Data.SqlClient;

var builder = WebApplication.CreateBuilder(args);
var configPath = Environment.GetEnvironmentVariable("MAM_CONFIG_PATH")
                 ?? Path.Combine(AppContext.BaseDirectory, "appsettings.Foundation.json");
var mamSettings = MamSettingsLoader.Load(configPath);
var build = BuildInfo.Current.WithEnvironment(mamSettings.Environment.Name);
var demoConfigured = string.Equals(mamSettings.Environment.Name, "Demo", StringComparison.OrdinalIgnoreCase)
                     && string.Equals(mamSettings.Database.Provider, "Sqlite", StringComparison.OrdinalIgnoreCase);
builder.Services.AddSingleton(mamSettings);
builder.Services.AddSingleton<IMetadataSchemaRegistry, BuiltInMetadataSchemaRegistry>();
builder.Services.AddSingleton(_ => new RuntimeInspectorLog("MAM.Api", build));

builder.Services
    .AddAuthentication(MamAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, MamAuthenticationHandler>(MamAuthenticationHandler.SchemeName, _ => { });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(MamSecurity.CatalogReadPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.CatalogRead));
    options.AddPolicy(MamSecurity.CatalogWritePolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.CatalogWrite));
    options.AddPolicy(MamSecurity.CatalogDeletePolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.CatalogDelete));
    options.AddPolicy(MamSecurity.AuditReadPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.AuditRead));
    options.AddPolicy(MamSecurity.AdministrationPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.Administration));

    options.AddPolicy(MamSecurity.TapeViewPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.TapeView));
    options.AddPolicy(MamSecurity.TapeCreatePolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.TapeCreate));
    options.AddPolicy(MamSecurity.TapeEditPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.TapeEdit));
    options.AddPolicy(MamSecurity.TapeDeletePolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.TapeDelete));
    options.AddPolicy(MamSecurity.TapePrintPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.TapePrint));
    options.AddPolicy(MamSecurity.TapeSearchPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.TapeSearch));
    options.AddPolicy(MamSecurity.TapeManageFormatsPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.TapeManageFormats));
    options.AddPolicy(MamSecurity.TapeManageDepartmentsPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.TapeManageDepartments));

    options.AddPolicy(MamSecurity.SystemFunctionsViewPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.SystemFunctionsView));
    options.AddPolicy(MamSecurity.SystemFunctionsManagePolicy, policy =>
        policy.RequireAuthenticatedUser().RequireClaim(MamSecurity.PermissionClaimType, MamPermissions.SystemFunctionsManage));
});

var secretResolver = new EnvironmentSecretResolver();
string sqlConnectionString = string.Empty;
var sqlConfigured = !demoConfigured
                    && string.Equals(mamSettings.Database.Provider, "SqlServer", StringComparison.OrdinalIgnoreCase)
                    && secretResolver.TryResolve(mamSettings.Database.ConnectionStringSecretRef, out sqlConnectionString);
if (demoConfigured)
{
    builder.Services.AddSingleton<DemoSqliteDatabase>();
    builder.Services.AddSingleton<IAuditSink, DemoSqliteAuditSink>();
    builder.Services.AddSingleton<IAssetCatalog, DemoSqliteAssetCatalog>();
    builder.Services.AddSingleton<ICurationService, DemoCurationService>();
    builder.Services.AddSingleton<IStorageObjectStore>(_ => new FileSystemStorageObjectStore(mamSettings.Storage.Primary));
    builder.Services.AddSingleton<IDurableUploadService, DemoDurableUploadService>();
    builder.Services.AddSingleton<IMediaProcessingService, DemoMediaProcessingService>();
    builder.Services.AddSingleton<IBackupProtectionService, DemoBackupProtectionService>();
    builder.Services.AddSingleton<IAdministrationService, DemoAdministrationService>();
    builder.Services.AddSingleton<IDiscoveryService, DemoDiscoveryService>();
    builder.Services.AddSingleton<IOperationsService, DemoOperationsService>();
    builder.Services.AddSingleton<IBulkImportStateStore, DemoBulkImportStateStore>();
    builder.Services.AddSingleton<IBulkImportService, BulkImportCoordinator>();
}
else if (sqlConfigured)
{
    var connections = new SqlServerConnectionFactory(
        sqlConnectionString,
        mamSettings.Database.CommandTimeoutSeconds,
        mamSettings.Database.EnableRetryOnFailure);
    builder.Services.AddSingleton(connections);
    builder.Services.AddSingleton<SqlServerMigrationRunner>();
    builder.Services.AddSingleton<IAuditSink, SqlServerAuditSink>();
    builder.Services.AddSingleton<IAssetCatalog, SqlServerAssetCatalog>();
    builder.Services.AddSingleton<ICurationService, SqlServerCurationService>();
    builder.Services.AddSingleton<IStorageObjectStore>(_ => new FileSystemStorageObjectStore(mamSettings.Storage.Primary));
    builder.Services.AddSingleton<IDurableUploadService, DurableUploadService>();
    builder.Services.AddSingleton<IMediaProcessingService, SqlServerMediaProcessingService>();
    builder.Services.AddSingleton<IBackupProtectionService, SqlServerBackupProtectionService>();
    builder.Services.AddSingleton<IBulkImportStateStore, SqlServerBulkImportStateStore>();
    builder.Services.AddSingleton<IBulkImportService, BulkImportCoordinator>();
}
else if (string.Equals(mamSettings.Environment.Name, "Development", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<IAuditSink, InMemoryAuditSink>();
    builder.Services.AddSingleton<IAssetCatalog, DevelopmentAssetCatalog>();
    builder.Services.AddSingleton<ICurationService>(_ => new UnavailableCurationService(
        "Search and metadata curation require the authoritative SQL Server store. Development catalog fallback does not become P05 authority."));
    builder.Services.AddSingleton<IDurableUploadService>(_ => new UnavailableDurableUploadService(
        "Durable upload requires the authoritative SQL Server session store. Development catalog fallback does not become upload authority."));
    builder.Services.AddSingleton<IMediaProcessingService>(_ => new UnavailableMediaProcessingService(
        "Media processing requires the authoritative SQL Server job store and verified Primary originals."));
    builder.Services.AddSingleton<IBackupProtectionService>(_ => new UnavailableBackupProtectionService(
        "Backup protection requires the authoritative SQL Server protection state and server-managed storage targets.",
        mamSettings.Storage.Primary.Id,
        mamSettings.Storage.Backup.Id));
    builder.Services.AddSingleton<IBulkImportService>(_ => new UnavailableBulkImportService(
        "Bulk folder import requires authoritative durable upload, discovery/category and session persistence services."));
}
else
{
    builder.Services.AddSingleton<IAuditSink, InMemoryAuditSink>();
    builder.Services.AddSingleton<IAssetCatalog>(_ => new UnavailableAssetCatalog(
        "Authoritative SQL Server catalog secret could not be resolved. Non-development catalog access is fail-closed."));
    builder.Services.AddSingleton<ICurationService>(_ => new UnavailableCurationService(
        "Authoritative SQL Server curation store could not be resolved. P05 search and curation are fail-closed."));
    builder.Services.AddSingleton<IDurableUploadService>(_ => new UnavailableDurableUploadService(
        "Authoritative SQL Server upload session store could not be resolved. Durable upload is fail-closed."));
    builder.Services.AddSingleton<IMediaProcessingService>(_ => new UnavailableMediaProcessingService(
        "Authoritative SQL Server processing job store could not be resolved. Media processing is fail-closed."));
    builder.Services.AddSingleton<IBackupProtectionService>(_ => new UnavailableBackupProtectionService(
        "Authoritative SQL Server protection state could not be resolved. Backup protection is fail-closed.",
        mamSettings.Storage.Primary.Id,
        mamSettings.Storage.Backup.Id));
    builder.Services.AddSingleton<IBulkImportService>(_ => new UnavailableBulkImportService(
        "Bulk folder import is fail-closed because the authoritative SQL Server services are unavailable."));
}

if (!demoConfigured)
    MAM.Api.P08AdministrationBootstrap.Add(builder.Services, sqlConfigured);
var app = builder.Build();
var runtimeInspector = app.Services.GetRequiredService<RuntimeInspectorLog>();
runtimeInspector.Write(new RuntimeDiagnosticEvent(
    "Information",
    "process-start",
    $"MAM.Api started. Runtime inspector log root: {runtimeInspector.RootPath}",
    Metadata: new Dictionary<string, string?>
    {
        ["logRoot"] = runtimeInspector.RootPath,
        ["environment"] = mamSettings.Environment.Name
    }));

if (demoConfigured)
    await app.Services.GetRequiredService<DemoSqliteDatabase>().EnsureInitializedAsync();

if (sqlConfigured && string.Equals(Environment.GetEnvironmentVariable("MAM_APPLY_MIGRATIONS"), "true", StringComparison.OrdinalIgnoreCase))
{
    if (!string.Equals(mamSettings.Database.MigrationMode, "Explicit", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("MAM_APPLY_MIGRATIONS requires Database.MigrationMode=Explicit.");

    var migrationDirectory = Environment.GetEnvironmentVariable("MAM_MIGRATIONS_PATH")
        ?? Path.Combine(Directory.GetCurrentDirectory(), "database", "migrations");
    await app.Services.GetRequiredService<SqlServerMigrationRunner>().ApplyDirectoryAsync(migrationDirectory);
}

app.Use(async (context, next) =>
{
    var correlationId = context.Request.Headers.TryGetValue("X-Correlation-ID", out var supplied)
        && !string.IsNullOrWhiteSpace(supplied.FirstOrDefault())
            ? supplied.First().Trim()
            : Guid.NewGuid().ToString("D");
    context.Response.Headers["X-Correlation-ID"] = correlationId;
    var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();

    try
    {
        await next();

        if (context.Response.StatusCode >= 400)
        {
            var elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            var requestPath = context.Request.Path.Value ?? string.Empty;
            var expectedOptionalNotFound = context.Response.StatusCode == StatusCodes.Status404NotFound
                && HttpMethods.IsGet(context.Request.Method)
                && ((requestPath.Contains("/processing/assets/", StringComparison.OrdinalIgnoreCase)
                        && requestPath.EndsWith("/technical", StringComparison.OrdinalIgnoreCase))
                    || (requestPath.Contains("/discovery/assets/", StringComparison.OrdinalIgnoreCase)
                        && (requestPath.EndsWith("/text/ocr", StringComparison.OrdinalIgnoreCase)
                            || requestPath.EndsWith("/text/transcript", StringComparison.OrdinalIgnoreCase))));
            runtimeInspector.Write(new RuntimeDiagnosticEvent(
                context.Response.StatusCode >= 500 ? "Error" : expectedOptionalNotFound ? "Information" : "Warning",
                "http-response",
                $"HTTP {context.Response.StatusCode} on {context.Request.Method} {context.Request.Path}",
                CorrelationId: correlationId,
                Route: context.Request.Path.Value,
                Method: context.Request.Method,
                Status: context.Response.StatusCode,
                User: context.User.Identity?.Name,
                Metadata: new Dictionary<string, string?>
                {
                    ["elapsedMs"] = elapsedMs.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
                    ["client"] = context.Request.Headers["X-MAM-Client"].FirstOrDefault()
                }));
        }
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        runtimeInspector.Write(new RuntimeDiagnosticEvent(
            "Information",
            "request-cancelled",
            "The client cancelled the request.",
            CorrelationId: correlationId,
            Route: context.Request.Path.Value,
            Method: context.Request.Method,
            User: context.User.Identity?.Name));
        app.Logger.LogDebug("Request {CorrelationId} was cancelled by the client on {Method} {Path}.", correlationId, context.Request.Method, context.Request.Path);
    }
    catch (SqlException ex)
    {
        runtimeInspector.Write(new RuntimeDiagnosticEvent(
            "Error",
            "sql-exception",
            ex.Message,
            ex.GetType().FullName,
            ex.ToString(),
            correlationId,
            context.Request.Path.Value,
            context.Request.Method,
            StatusCodes.Status503ServiceUnavailable,
            context.User.Identity?.Name,
            new Dictionary<string, string?>
            {
                ["sqlNumber"] = ex.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["client"] = context.Request.Headers["X-MAM-Client"].FirstOrDefault()
            }));
        app.Logger.LogError(ex, "SQL request failure {CorrelationId} on {Method} {Path}.", correlationId, context.Request.Method, context.Request.Path);
        if (context.Response.HasStarted) throw;
        context.Response.Clear();
        context.Response.Headers["X-Correlation-ID"] = correlationId;
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "database_temporarily_unavailable",
            detail = "The MAM database could not complete this request. Retry the operation; if it persists, use the correlation ID for server diagnostics.",
            correlationId
        });
    }
    catch (Exception ex)
    {
        runtimeInspector.Write(new RuntimeDiagnosticEvent(
            "Error",
            "unhandled-api-exception",
            ex.Message,
            ex.GetType().FullName,
            ex.ToString(),
            correlationId,
            context.Request.Path.Value,
            context.Request.Method,
            StatusCodes.Status500InternalServerError,
            context.User.Identity?.Name,
            new Dictionary<string, string?>
            {
                ["client"] = context.Request.Headers["X-MAM-Client"].FirstOrDefault()
            }));
        app.Logger.LogError(ex, "Unhandled API request failure {CorrelationId} on {Method} {Path}.", correlationId, context.Request.Method, context.Request.Path);
        if (context.Response.HasStarted) throw;
        context.Response.Clear();
        context.Response.Headers["X-Correlation-ID"] = correlationId;
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "unexpected_api_failure",
            detail = "The API could not complete this request. Use the correlation ID for server diagnostics.",
            correlationId
        });
    }
});

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => Results.Ok(new
{
    product = mamSettings.Environment.DisplayNameEn,
    phase = "P08",
    environment = mamSettings.Environment.Name,
    catalogProvider = demoConfigured ? "SqliteDemo" : sqlConfigured ? "SqlServer" : string.Equals(mamSettings.Environment.Name, "Development", StringComparison.OrdinalIgnoreCase) ? "DevelopmentMemory" : "Unavailable",
    primaryStorageTarget = mamSettings.Storage.Primary.Id,
    backupStorageTarget = mamSettings.Storage.Backup.Id
}));
app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" }));
app.MapGet("/health/config", () => Results.Ok(new { status = "Healthy", site = mamSettings.Environment.SiteCode }));
app.MapGet("/health/ready", async (IAssetCatalog catalog, CancellationToken cancellationToken) =>
{
    var health = await catalog.GetHealthAsync(cancellationToken);
    return health.IsReady
        ? Results.Ok(new { status = "Ready", catalog = health })
        : Results.Json(new { status = "Degraded", catalog = health }, statusCode: StatusCodes.Status503ServiceUnavailable);
});
app.MapGet("/health/storage", async (IDurableUploadService uploads, CancellationToken cancellationToken) =>
{
    var health = await uploads.GetHealthAsync(cancellationToken);
    return health.IsReady
        ? Results.Ok(new { status = "Ready", upload = health })
        : Results.Json(new { status = "Degraded", upload = health }, statusCode: StatusCodes.Status503ServiceUnavailable);
});
app.MapGet("/health/processing", async (IMediaProcessingService processing, CancellationToken cancellationToken) =>
{
    var health = await processing.GetHealthAsync(cancellationToken);
    return health.IsReady
        ? Results.Ok(new { status = "Ready", processing = health })
        : Results.Json(new { status = "Degraded", processing = health }, statusCode: StatusCodes.Status503ServiceUnavailable);
});
app.MapGet("/health/curation", async (ICurationService curation, CancellationToken cancellationToken) =>
{
    var health = await curation.GetHealthAsync(cancellationToken);
    return health.IsReady
        ? Results.Ok(new { status = "Ready", curation = health })
        : Results.Json(new { status = "Degraded", curation = health }, statusCode: StatusCodes.Status503ServiceUnavailable);
});
app.MapGet("/health/protection", async (IBackupProtectionService protection, CancellationToken cancellationToken) =>
{
    var health = await protection.GetHealthAsync(cancellationToken);
    return health.IsReady
        ? Results.Ok(new { status = "Ready", protection = health })
        : Results.Json(new { status = "Degraded", protection = health }, statusCode: StatusCodes.Status503ServiceUnavailable);
});
app.MapGet("/version", () => Results.Ok(build));

var configuredApiBasePath = string.IsNullOrWhiteSpace(mamSettings.Server.ApiBasePath)
    ? "/api"
    : $"/{mamSettings.Server.ApiBasePath.Trim('/')}";
MAM.Api.P08AdministrationEndpoints.Map(app, configuredApiBasePath);
MAM.Api.BulkImportEndpoints.Map(app, configuredApiBasePath);
MAM.Api.T22SystemFunctionEndpoints.Map(app, configuredApiBasePath);
MAM.Api.T22ReportingEndpoints.Map(app, configuredApiBasePath);
var api = app.MapGroup($"{configuredApiBasePath}/v1");
MAM.Api.RuntimeInspectorEndpoints.Map(api, runtimeInspector);

api.MapGet("/session", (ClaimsPrincipal principal) => Results.Ok(new
{
    userId = principal.FindFirstValue(ClaimTypes.NameIdentifier),
    displayName = principal.Identity?.Name,
    roles = principal.FindAll(ClaimTypes.Role).Select(claim => claim.Value).Distinct().ToArray(),
    permissions = principal.FindAll(MamSecurity.PermissionClaimType).Select(claim => claim.Value).Distinct().ToArray()
})).RequireAuthorization();

api.MapGet("/metadata/schemas", (IMetadataSchemaRegistry registry) => Results.Ok(registry.List()))
    .RequireAuthorization(MamSecurity.CatalogReadPolicy);

api.MapPost("/metadata/schemas/{schemaKey}/validate", (
    string schemaKey,
    MetadataValidationRequest request,
    IMetadataSchemaRegistry registry) =>
{
    var errors = registry.Validate(schemaKey, request.Values ?? new Dictionary<string, string?>());
    return errors.Count == 0 ? Results.Ok(new { valid = true }) : Results.BadRequest(new { valid = false, errors });
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapGet("/catalog/assets", async (IAssetCatalog catalog, CancellationToken cancellationToken) =>
{
    var unavailable = await CatalogUnavailableAsync(catalog, cancellationToken);
    if (unavailable is not null) return unavailable;
    return Results.Ok(await catalog.ListAsync(cancellationToken));
}).RequireAuthorization(MamSecurity.CatalogReadPolicy);

api.MapGet("/catalog/assets/{assetId:guid}", async (Guid assetId, IAssetCatalog catalog, CancellationToken cancellationToken) =>
{
    var unavailable = await CatalogUnavailableAsync(catalog, cancellationToken);
    if (unavailable is not null) return unavailable;
    var asset = await catalog.GetAsync(new AssetId(assetId), cancellationToken);
    return asset is null ? Results.NotFound() : Results.Ok(asset);
}).RequireAuthorization(MamSecurity.CatalogReadPolicy);

api.MapPost("/catalog/assets", async (
    CreateAssetRequest request,
    ClaimsPrincipal principal,
    IAssetCatalog catalog,
    CancellationToken cancellationToken) =>
{
    var actorId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown";
    var result = await catalog.CreateAsync(request.Title, actorId, cancellationToken);
    return result.Status switch
    {
        CatalogMutationStatus.Created => Results.Created($"{configuredApiBasePath}/v1/catalog/assets/{result.Asset!.Id:D}", result.Asset),
        CatalogMutationStatus.Invalid => Results.BadRequest(new { error = "invalid_asset", detail = result.Error }),
        CatalogMutationStatus.Unavailable => Results.Json(new { error = "catalog_unavailable", detail = result.Error }, statusCode: StatusCodes.Status503ServiceUnavailable),
        _ => Results.Problem("Unexpected catalog result.")
    };
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapPatch("/catalog/assets/{assetId:guid}/title", async (
    Guid assetId,
    UpdateAssetTitleRequest request,
    ClaimsPrincipal principal,
    IAssetCatalog catalog,
    CancellationToken cancellationToken) =>
{
    var actorId = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown";
    var result = await catalog.UpdateTitleAsync(new AssetId(assetId), request.Title, request.ExpectedVersion, actorId, cancellationToken);
    return result.Status switch
    {
        CatalogMutationStatus.Updated => Results.Ok(result.Asset),
        CatalogMutationStatus.NotFound => Results.NotFound(),
        CatalogMutationStatus.Conflict => Results.Conflict(new { error = "concurrency_conflict", detail = result.Error, current = result.Asset }),
        CatalogMutationStatus.Invalid => Results.BadRequest(new { error = "invalid_asset", detail = result.Error }),
        CatalogMutationStatus.Unavailable => Results.Json(new { error = "catalog_unavailable", detail = result.Error }, statusCode: StatusCodes.Status503ServiceUnavailable),
        _ => Results.Problem("Unexpected catalog result.")
    };
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapGet("/curation/policy", (ICurationService curation) => Results.Ok(curation.Policy))
    .RequireAuthorization(MamSecurity.CatalogReadPolicy);

api.MapGet("/curation/search", async (
    string? query,
    string? lifecycle,
    string? category,
    string? tag,
    Guid? collectionId,
    int? page,
    int? pageSize,
    bool? includeFacets,
    ICurationService curation,
    CancellationToken cancellationToken) =>
{
    try
    {
        var result = await curation.SearchAsync(new CurationSearchRequest(
            query,
            lifecycle,
            category,
            tag,
            collectionId,
            page ?? 1,
            pageSize ?? 50,
            includeFacets ?? true), cancellationToken);
        return Results.Ok(result);
    }
    catch (CurationRequestException ex) { return CurationFailure(ex); }
}).RequireAuthorization(MamSecurity.CatalogReadPolicy);

api.MapGet("/curation/assets/{assetId:guid}/metadata", async (Guid assetId,ICurationService curation,CancellationToken cancellationToken) =>
{
    try { var metadata=await curation.GetMetadataAsync(assetId,cancellationToken); return metadata is null?Results.NotFound():Results.Ok(metadata); }
    catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogReadPolicy);

api.MapPut("/curation/assets/{assetId:guid}/metadata", async (Guid assetId,AssetMetadataUpdateRequest request,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try { var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown"; return Results.Ok(await curation.UpdateMetadataAsync(assetId,request,actor,cancellationToken)); }
    catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapPost("/curation/assets/bulk-metadata", async (BulkMetadataRequest request,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try { var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown"; return Results.Ok(await curation.BulkUpdateMetadataAsync(request,actor,cancellationToken)); }
    catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapPost("/curation/assets/{assetId:guid}/archive", async (Guid assetId,LifecycleMutationRequest request,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try { var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown"; return Results.Ok(await curation.SetArchivedAsync(assetId,true,request.ExpectedVersion,actor,cancellationToken)); }
    catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapPost("/curation/assets/{assetId:guid}/restore", async (Guid assetId,LifecycleMutationRequest request,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try { var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown"; return Results.Ok(await curation.SetArchivedAsync(assetId,false,request.ExpectedVersion,actor,cancellationToken)); }
    catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapGet("/curation/collections", async (ICurationService curation,CancellationToken cancellationToken) =>
{
    try{return Results.Ok(await curation.ListCollectionsAsync(cancellationToken));}catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogReadPolicy);

api.MapPost("/curation/collections", async (CreateCollectionRequest request,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try{var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";return Results.Ok(await curation.CreateCollectionAsync(request,actor,cancellationToken));}catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapPut("/curation/collections/{collectionId:guid}", async (Guid collectionId,UpdateCollectionRequest request,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try{var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";return Results.Ok(await curation.UpdateCollectionAsync(collectionId,request,actor,cancellationToken));}catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapDelete("/curation/collections/{collectionId:guid}", async (Guid collectionId,long expectedVersion,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try{var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";await curation.DeleteCollectionAsync(collectionId,expectedVersion,actor,cancellationToken);return Results.NoContent();}catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapPost("/curation/collections/{collectionId:guid}/assets/{assetId:guid}", async (Guid collectionId,Guid assetId,CollectionMembershipRequest request,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try{var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";return Results.Ok(await curation.AddToCollectionAsync(collectionId,assetId,request.ExpectedVersion,actor,cancellationToken));}catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapDelete("/curation/collections/{collectionId:guid}/assets/{assetId:guid}", async (Guid collectionId,Guid assetId,long expectedVersion,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try{var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";return Results.Ok(await curation.RemoveFromCollectionAsync(collectionId,assetId,expectedVersion,actor,cancellationToken));}catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapGet("/curation/tags", async (string? query,ICurationService curation,CancellationToken cancellationToken) =>
{
    try{return Results.Ok(await curation.ListTagsAsync(query,cancellationToken));}catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogReadPolicy);

api.MapPost("/curation/tags", async (CreateTagRequest request,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try{var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";return Results.Ok(await curation.CreateTagAsync(request,actor,cancellationToken));}catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapPut("/curation/tags/{tagId:guid}", async (Guid tagId,UpdateTagRequest request,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try{var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";return Results.Ok(await curation.UpdateTagAsync(tagId,request,actor,cancellationToken));}catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapDelete("/curation/tags/{tagId:guid}", async (Guid tagId,long expectedVersion,bool? removeFromAssets,ClaimsPrincipal principal,ICurationService curation,CancellationToken cancellationToken) =>
{
    try{var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";return Results.Ok(await curation.DeleteTagAsync(tagId,expectedVersion,removeFromAssets==true,actor,cancellationToken));}catch(CurationRequestException ex){return CurationFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapPost("/uploads/sessions", async (CreateUploadSessionRequest request,ClaimsPrincipal principal,IDurableUploadService uploads,CancellationToken cancellationToken) =>
{
    try{var actorId=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";var session=await uploads.CreateSessionAsync(request,actorId,cancellationToken);return Results.Created($"{configuredApiBasePath}/v1/uploads/sessions/{session.Session.SessionId:D}",session);}catch(UploadRequestException ex){return UploadFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapGet("/uploads/sessions/{sessionId:guid}", async (Guid sessionId,IDurableUploadService uploads,CancellationToken cancellationToken) =>
{
    try{return Results.Ok(await uploads.GetSessionAsync(sessionId,cancellationToken));}catch(UploadRequestException ex){return UploadFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogReadPolicy);

api.MapPut("/uploads/sessions/{sessionId:guid}/chunks", async (Guid sessionId,long offset,HttpRequest request,ClaimsPrincipal principal,IDurableUploadService uploads,CancellationToken cancellationToken) =>
{
    try{var chunkSha=request.Headers["X-Chunk-SHA256"].FirstOrDefault();if(string.IsNullOrWhiteSpace(chunkSha))return Results.BadRequest(new{error="chunk_sha256_required",detail="X-Chunk-SHA256 header is required."});var actorId=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";return Results.Ok(await uploads.PutChunkAsync(sessionId,offset,chunkSha,request.Body,actorId,cancellationToken));}catch(UploadRequestException ex){return UploadFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapPost("/uploads/sessions/{sessionId:guid}/finalize", async (Guid sessionId,ClaimsPrincipal principal,IDurableUploadService uploads,IMediaProcessingService processing,CancellationToken cancellationToken) =>
{
    try
    {
        var actorId=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";
        var session=await uploads.GetSessionAsync(sessionId,cancellationToken);
        var finalized=await uploads.FinalizeAsync(sessionId,actorId,cancellationToken);

        foreach(var profileId in BuiltInProcessingProfiles.AutomaticForUpload(session.Session.OriginalFileName))
        {
            try { await processing.EnqueueAsync(finalized.AssetId,profileId,actorId,cancellationToken); }
            catch(ProcessingRequestException) { }
        }

        return Results.Ok(finalized);
    }
    catch(UploadRequestException ex){return UploadFailure(ex);}
}).RequireAuthorization(MamSecurity.CatalogWritePolicy);

api.MapGet("/processing/profiles", (IMediaProcessingService processing) => Results.Ok(processing.Profiles)).RequireAuthorization(MamSecurity.CatalogReadPolicy);
api.MapGet("/processing/jobs", async (int? limit,IMediaProcessingService processing,CancellationToken cancellationToken) => {try{return Results.Ok(await processing.ListJobsAsync(limit??100,cancellationToken));}catch(ProcessingRequestException ex){return ProcessingFailure(ex);}}).RequireAuthorization(MamSecurity.CatalogReadPolicy);
api.MapPost("/processing/assets/{assetId:guid}/jobs", async (Guid assetId,EnqueueProcessingRequest request,ClaimsPrincipal principal,IMediaProcessingService processing,CancellationToken cancellationToken)=>{try{var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";return Results.Ok(await processing.EnqueueAsync(assetId,request.ProfileId,actor,cancellationToken));}catch(ProcessingRequestException ex){return ProcessingFailure(ex);}}).RequireAuthorization(MamSecurity.CatalogWritePolicy);
api.MapPost("/processing/jobs/{jobId:guid}/retry", async (Guid jobId,ClaimsPrincipal principal,IMediaProcessingService processing,CancellationToken cancellationToken)=>{try{var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier)??"unknown";return Results.Ok(await processing.RetryAsync(jobId,actor,cancellationToken));}catch(ProcessingRequestException ex){return ProcessingFailure(ex);}}).RequireAuthorization(MamSecurity.CatalogWritePolicy);
api.MapGet("/processing/assets/{assetId:guid}/technical", async (Guid assetId,IMediaProcessingService processing,CancellationToken cancellationToken)=>{try{var technical=await processing.GetTechnicalMetadataAsync(assetId,cancellationToken);return technical is null?Results.NotFound():Results.Ok(technical);}catch(ProcessingRequestException ex){return ProcessingFailure(ex);}}).RequireAuthorization(MamSecurity.CatalogReadPolicy);
api.MapGet("/processing/assets/{assetId:guid}/derivatives", async (Guid assetId,IMediaProcessingService processing,CancellationToken cancellationToken)=>{try{return Results.Ok(await processing.ListDerivativesAsync(assetId,cancellationToken));}catch(ProcessingRequestException ex){return ProcessingFailure(ex);}}).RequireAuthorization(MamSecurity.CatalogReadPolicy);
api.MapGet("/processing/assets/{assetId:guid}/derivatives/{derivativeId:guid}/content", async (Guid assetId,Guid derivativeId,IMediaProcessingService processing,CancellationToken cancellationToken)=>{try{var payload=await processing.OpenDerivativeAsync(assetId,derivativeId,cancellationToken);return payload is null?Results.NotFound():Results.Stream(payload.Content,payload.ContentType,fileDownloadName:payload.FileName,enableRangeProcessing:true);}catch(ProcessingRequestException ex){return ProcessingFailure(ex);}}).RequireAuthorization(MamSecurity.CatalogReadPolicy);
api.MapGet("/processing/assets/{assetId:guid}/preview/original", async (Guid assetId,IMediaProcessingService processing,CancellationToken cancellationToken)=>{try{var payload=await processing.OpenOriginalPreviewAsync(assetId,cancellationToken);return payload is null?Results.NotFound():Results.Stream(payload.Content,payload.ContentType,fileDownloadName:payload.FileName,enableRangeProcessing:true);}catch(ProcessingRequestException ex){return ProcessingFailure(ex);}}).RequireAuthorization(MamSecurity.CatalogReadPolicy);

api.MapGet("/protection/reconciliation", async (Guid? after, int? limit, IBackupProtectionService protection, CancellationToken token) =>
{
    if (protection is not SqlServerBackupProtectionService sql) return Results.StatusCode(503);
    return Results.Ok(await sql.ReconcileAsync(after, limit ?? 20, token));
}).RequireAuthorization(MamSecurity.AdministrationPolicy);
api.MapPost("/protection/reconciliation/{assetId:guid}/restore", async (Guid assetId, System.Security.Claims.ClaimsPrincipal principal, IBackupProtectionService protection, CancellationToken token) =>
{
    if (protection is not SqlServerBackupProtectionService sql) return Results.StatusCode(503);
    return await sql.RestoreMissingOriginalAsync(assetId, principal.Identity?.Name ?? "unknown", token)
        ? Results.Ok(new { restored = true, assetId })
        : Results.Conflict(new { error = "storage_restore_not_eligible" });
}).RequireAuthorization(MamSecurity.AdministrationPolicy).RequireAuthorization(MamSecurity.CatalogDeletePolicy);
api.MapGet("/protection/summary", async (IBackupProtectionService protection,CancellationToken cancellationToken)=>Results.Ok(await protection.GetSummaryAsync(cancellationToken))).RequireAuthorization(MamSecurity.CatalogReadPolicy);
api.MapGet("/protection/assets/{assetId:guid}", async (Guid assetId,IBackupProtectionService protection,CancellationToken cancellationToken)=>{var record=await protection.GetAsync(assetId,cancellationToken);return record is null?Results.NotFound():Results.Ok(record);}).RequireAuthorization(MamSecurity.CatalogReadPolicy);
api.MapPost("/protection/queue", async (IBackupProtectionService protection,CancellationToken cancellationToken)=>Results.Ok(new{queued=await protection.QueueEligibleOriginalsAsync(cancellationToken)})).RequireAuthorization(MamSecurity.AdministrationPolicy);
api.MapPost("/protection/integrity/recheck", async (int? olderThanHours,IBackupProtectionService protection,CancellationToken cancellationToken)=>{var hours=Math.Clamp(olderThanHours??24,0,24*365);return Results.Ok(new{queued=await protection.QueueIntegrityRechecksAsync(DateTimeOffset.UtcNow.AddHours(-hours),cancellationToken),olderThanHours=hours});}).RequireAuthorization(MamSecurity.AdministrationPolicy);
api.MapGet("/audit/recent", async (int? limit,IAuditSink audit,CancellationToken cancellationToken)=>Results.Ok(await audit.ListRecentAsync(limit??50,cancellationToken))).RequireAuthorization(MamSecurity.AuditReadPolicy);

app.Run();

static async ValueTask<IResult?> CatalogUnavailableAsync(IAssetCatalog catalog,CancellationToken cancellationToken){var health=await catalog.GetHealthAsync(cancellationToken);return health.IsReady?null:Results.Json(new{error="catalog_unavailable",detail=health.Detail},statusCode:StatusCodes.Status503ServiceUnavailable);}
static IResult UploadFailure(UploadRequestException ex)=>Results.Json(new{error=ex.Code,detail=ex.Message,existingAssetId=ex.ExistingAssetId},statusCode:ex.StatusCode);
static IResult ProcessingFailure(ProcessingRequestException ex)=>Results.Json(new{error=ex.Code,detail=ex.Message},statusCode:ex.StatusCode);
static IResult CurationFailure(CurationRequestException ex)=>Results.Json(new{error=ex.Code,detail=ex.Message,current=ex.Current},statusCode:ex.StatusCode);
internal sealed record CreateAssetRequest(string Title);
internal sealed record UpdateAssetTitleRequest(string Title,long ExpectedVersion);
internal sealed record MetadataValidationRequest(IReadOnlyDictionary<string,string?>? Values);
internal sealed record EnqueueProcessingRequest(string ProfileId);