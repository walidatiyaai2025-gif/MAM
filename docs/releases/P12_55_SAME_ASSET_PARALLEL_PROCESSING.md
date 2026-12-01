# MAM 0.12.19-p12.55 — Same-asset parallel media processing

## Requirement
A single uploaded media asset currently creates multiple durable processing profiles (inspection, proxy/preview, transcription/OCR). In production p12.54 the Worker leased **one** processing job per cycle, forcing independent jobs for the same original asset to wait for each other. The owner requires independent profiles for **the same asset** to execute concurrently without processing multiple unrelated original files together.

## Implementation
- On each polling cycle, the Worker leases one normal job via the existing authoritative SQL service. If its profile is independent, it **immediately starts** that job and then leases up to three additional independent profiles **with the same AssetId**.
- Eligible profiles: inspect, video proxy, image preview, audio preview, PDF inline and OCR/transcription. They each retain their original durable JobId/LeaseOwner, heartbeat, success/failure, retry, audit events and temporary job-specific file path.
- The SQL sibling lease uses `AssetId=@AssetId`, bounded generated exclusion parameters, `UPDLOCK,READPAST,ROWLOCK`, and an explicit active-profile check; it cannot grab an unrelated asset or a dependent profile.
- The profile dependency frontier remains unchanged: `visual-segments-v1` is queued after successful transcription and `visual-index-v1` after image preview. Neither is eligible for concurrent sibling selection.
- Jobs complete separately: a failed sibling is reported independently and does not cancel or undo successful siblings. `Task.WhenAll` joins all started work before the Worker begins another asset/cycle.
- If a sibling lease SQL call times out, the first already-leased job continues with its own heartbeat; after all started jobs finish the existing bounded SQL retry/backoff policy resumes.
- Concurrency-safe technical metadata upsert in both media and document processors, and `HOLDLOCK` on the search-content upsert, prevent races on initial per-asset rows.

## Settings and performance
New optional setting `Jobs.MaxConcurrentIndependentProfilesPerAsset`, default **4** for production including existing configuration files that omit the key. Supported range 1–4; `1` disables same-asset parallel batches without uninstall/reinstall. The separate existing `Jobs.MaxConcurrentMediaJobsPerWorker` is retained for backwards compatibility; p12.55 intentionally schedules only **one asset per Worker polling cycle** and does not add unrelated-asset fan-out.

Each profile currently stages its own local processing copy and runs its own FFmpeg/Whisper/OCR tool as needed. Four active profiles can increase CPU, RAM, SQL and disk I/O demand: monitor media host resources and reduce `MaxConcurrentIndependentProfilesPerAsset` to 2 (or 1) if the environment is constrained. This update does **not** implement a shared local staging-file cache.

## Validation
- .NET build + foundation checks;
- `MAM.SameAssetParallel.Acceptance`: four jobs start before any finishes, jobs are restricted to one AssetId, dependent profiles stay queued, one failed job does not cancel siblings, cap 1 restores sequential mode, unexpected asset fails closed, and sibling leasing failure does not abandon the first job;
- CI P04 processing and SQL-backed acceptance, P09/P10/P11/P12 setup, install/release checks;
- official signed-off artifact from exact final main SHA (Manifest/SHA-256/Release evidence).

## Upgrade & recovery
Install `DiwanMAM-Server-Setup-0.12.19-p12.55-x64.exe` over the existing server using the protected upgrade workflow. Preserve configuration, DPAPI credentials, SQL database, originals and Backup/Primary paths. Do not uninstall first; do not modify live SQL jobs or reset their attempts.

After deployment verify the server reports p12.55, the Worker is Running, and two or more distinct `ProfileId` jobs with **the same AssetId** can be simultaneously `State=1` while progress and completion remain independent. Actual production throughput/site test is a separate owner acceptance gate and is not claimed by CI.

### Read-only site verification query
```sql
SELECT AssetId, COUNT(*) AS ConcurrentJobs,
       STRING_AGG(CONVERT(nvarchar(max),ProfileId), ', ') AS Profiles
FROM dbo.MamProcessingJob
WHERE State=1
GROUP BY AssetId HAVING COUNT(*) > 1
ORDER BY ConcurrentJobs DESC;
```
